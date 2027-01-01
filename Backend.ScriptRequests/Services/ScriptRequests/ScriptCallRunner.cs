using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Backend.Models.ScriptRequests;
using Pooshit.Http;

namespace Backend.Services.ScriptRequests;

/// <inheritdoc />
/// <param name="http">A transport without redirects and timeout, over a <see cref="CancellableCallHandler"/>.</param>
/// <param name="limits">What a run may use.</param>
/// <param name="logger">The log.</param>
public sealed class ScriptCallRunner(IHttpService http, CallLimits limits, ILogger<ScriptCallRunner> logger) : IScriptCallRunner {

    /// <summary>The name of the HTTP client.</summary>
    public const string ClientName = "ScriptRequestsCalls";

    /// <inheritdoc />
    public async Task<int[]> CheckAsync(Guid check, ScriptAccess access, ScriptStep[] steps) {
        using CancellationTokenSource deadline = new(limits.Check);

        string token = await TokenAsync(check, access, deadline.Token);
        if (token == null)
            return null;

        List<int> unfit = [];
        for (int i = 0; i < steps.Length; i++) {
            bool fits = await FitsAsync(check, access, token, steps[i], deadline.Token);
            if (deadline.IsCancellationRequested)
                return null;
            if (!fits)
                unfit.Add(i + 1);
        }

        return [.. unfit];
    }

    /// <inheritdoc />
    public async Task<ScriptOutcome> RunAsync(long id, ScriptCallRun run, Func<string, Task<bool>> save, CancellationToken ct) {
        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(limits.Run);

        string token = await TokenAsync(id, run.Access, deadline.Token);
        if (token == null)
            return deadline.IsCancellationRequested ? Ended([], 1, run) : Failed(["no login; nothing sent"]);

        for (int i = 0; i < run.Steps.Length; i++)
            if (!await FitsAsync(id, run.Access, token, run.Steps[i], deadline.Token))
                return deadline.IsCancellationRequested
                    ? Ended([], 1, run)
                    : Failed([$"step {i + 1}: the condition does not fit or could not be read; nothing sent"]);

        List<string> lines = [];
        for (int i = 0; i < run.Steps.Length; i++) {
            ScriptStep step = run.Steps[i];
            int number = i + 1;
            (bool fits, string body, JsonNode record) = await PrepareAsync(id, run.Access, token, step, deadline.Token);
            if (!fits)
                return deadline.IsCancellationRequested
                    ? Ended(lines, number, run)
                    : Failed([.. lines, $"step {number}: the condition does not fit or could not be read", .. NotSent(number + 1, run)]);

            if (!await SaveAsync(id, save, [.. lines, $"step {number}: is being sent"]))
                return Failed([.. lines, $"step {number}: not sent, the progress could not be saved", .. NotSent(number + 1, run)]);
            if (deadline.IsCancellationRequested)
                return Ended(lines, number, run);

            int status;
            try {
                using CancellationTokenSource call = Budget(deadline.Token);
                using HttpResponseMessage response = await SendAsync(new HttpMethod(step.Method), Address(run.Access, step.Path), token,
                    body == null ? new ByteArrayContent([]) : new StringContent(body, Encoding.UTF8, "application/json"), call.Token);
                status = (int)response.StatusCode;
            } catch (Exception exception) {
                LogFailure(LogLevel.Error, "call.unanswered", id, exception, number);
                return Unknown([.. lines, $"step {number}: no answer, it may have been done", .. NotSent(number + 1, run)]);
            }

            logger.LogInformation("event=script-request.call.answered id={Id} step={Step} status={Status}", id, number, status);
            if (status is >= 400 and < 500 and not (int)HttpStatusCode.RequestTimeout)
                return Failed([.. lines, $"step {number}: refused with {status}", .. NotSent(number + 1, run)]);
            if (status is < 200 or >= 300)
                return Unknown([.. lines, $"step {number}: answered {status} and may have been done", .. NotSent(number + 1, run)]);

            if (record != null) {
                (bool read, JsonNode after) = await ReadAsync(id, run.Access, token, step.Path, deadline.Token);
                bool? expected = read ? Judge(id, () => AsExpected(step, record, after)) : null;
                if (expected == null)
                    return Unknown([.. lines, $"step {number}: accepted with {status}, but not confirmed", .. NotSent(number + 1, run)]);
                if (expected == false)
                    return Failed([.. lines, $"step {number}: sent and accepted with {status}, but the record is not as expected",
                        .. NotSent(number + 1, run)]);
            }

            lines.Add($"step {number}: accepted with {status}");
        }

        return new(null, string.Join('\n', lines), Accepted: true);
    }

    static ScriptOutcome Failed(IEnumerable<string> lines) => new(null, string.Join('\n', lines));

    static ScriptOutcome Unknown(IEnumerable<string> lines) => new(null, string.Join('\n', lines), true);

    static ScriptOutcome Ended(IEnumerable<string> lines, int from, ScriptCallRun run) =>
        Failed([.. lines, "the run ran out of time or DiVoid stopped", .. NotSent(from, run)]);

    static IEnumerable<string> NotSent(int from, ScriptCallRun run) {
        if (from > run.Steps.Length)
            return [];
        return [from == run.Steps.Length ? $"step {from}: not sent" : $"steps {from} to {run.Steps.Length}: not sent"];
    }

    static Uri Address(ScriptAccess access, string path) => new(new Uri(access.Address), path);

    static bool HoldsOld(ScriptStep step, JsonNode record, out JsonObject holder) {
        holder = ScriptFields.Find(record, step.Field).Holder;
        return holder != null && Holds(record, step.Field, step.Old == null ? "missing" : "value", step.Old);
    }

    static bool Holds(JsonNode answer, string[] field, string expect, string value) {
        (bool decided, bool there, JsonNode found, _) = ScriptFields.Find(answer, field);
        return decided && expect switch {
            "missing" => !there,
            "empty" => there && found == null,
            "value" => there && JsonNode.DeepEquals(found, JsonNode.Parse(value)),
            "count" => there && found is JsonArray list && list.Count == int.Parse(value),
            _ => false
        };
    }

    static bool AsExpected(ScriptStep step, JsonNode sent, JsonNode after) {
        (_, bool there, JsonNode value, JsonObject holder) = ScriptFields.Find(after, step.Field);
        if (!there || !JsonNode.DeepEquals(value, JsonNode.Parse(step.New)))
            return false;

        holder[step.Field[^1]] = JsonNode.Parse(step.New);
        return ScriptJson.Written(after) == ScriptJson.Written(sent);
    }

    static bool QuotesAnswer(Exception exception) => exception switch {
        JsonException or ArgumentException or InvalidOperationException or FormatException => true,
        HttpRequestException { HttpRequestError: HttpRequestError.InvalidResponse } => true,
        HttpIOException { HttpRequestError: HttpRequestError.InvalidResponse } => true,
        _ => exception.InnerException != null && QuotesAnswer(exception.InnerException)
    };

    void LogFailure(LogLevel level, string what, object id, Exception exception, int? step = null) {
        bool quotes = QuotesAnswer(exception);
        logger.Log(level, quotes ? null : exception, "event=script-request.{What} id={Id} step={Step} error={Error} trace={Trace}", what, id,
            step, exception.GetType().Name, quotes ? exception.StackTrace : null);
    }

    bool? Judge(object id, Func<bool> look) {
        try {
            return look();
        } catch (Exception exception) {
            LogFailure(LogLevel.Warning, "answer.unusable", id, exception);
            return null;
        }
    }

    async Task<bool> SaveAsync(long id, Func<string, Task<bool>> save, IEnumerable<string> lines) {
        try {
            return await save(string.Join('\n', lines));
        } catch (Exception exception) {
            logger.LogError(exception, "event=script-request.progress.unsaved id={Id}", id);
            return false;
        }
    }

    async Task<(bool Fits, string Body, JsonNode Record)> PrepareAsync(long id, ScriptAccess access, string token, ScriptStep step,
        CancellationToken ct) {
        if (step.Form != "change")
            return (await FitsAsync(id, access, token, step, ct), step.Body, null);

        (bool read, JsonNode record) = await ReadAsync(id, access, token, step.Path, ct);
        JsonObject holder = null;
        if (!read || Judge(id, () => HoldsOld(step, record, out holder)) != true)
            return default;

        holder[step.Field[^1]] = JsonNode.Parse(step.New);
        return (true, ScriptJson.Write(record), record);
    }

    async Task<bool> FitsAsync(object id, ScriptAccess access, string token, ScriptStep step, CancellationToken ct) {
        if (step.Form == "change") {
            (bool read, JsonNode record) = await ReadAsync(id, access, token, step.Path, ct);
            return read && Judge(id, () => HoldsOld(step, record, out _)) == true;
        }

        foreach (ScriptCondition condition in step.Conditions) {
            (bool read, JsonNode answer) = await ReadAsync(id, access, token, condition.Path, ct);
            if (!read || Judge(id, () => Holds(answer, condition.Field, condition.Expect, condition.Value)) != true)
                return false;
        }

        return true;
    }

    async Task<string> TokenAsync(object id, ScriptAccess access, CancellationToken ct) {
        Dictionary<string, string> form = new() {
            ["grant_type"] = access.User == null ? "client_credentials" : "password",
            ["client_id"] = access.ClientId,
            ["client_secret"] = access.ClientSecret
        };
        if (access.User != null) {
            form["username"] = access.User;
            form["password"] = access.Password ?? "";
        }

        try {
            using CancellationTokenSource call = Budget(ct);
            using HttpResponseMessage response = await SendAsync(HttpMethod.Post, new Uri(access.TokenAddress), null,
                new FormUrlEncodedContent(form), call.Token);
            (bool read, JsonNode answer) = await AnswerAsync(response, call.Token);
            if (read && answer is JsonObject record && record["access_token"]?.GetValueKind() == JsonValueKind.String)
                return record["access_token"].GetValue<string>();

            logger.LogError("event=script-request.login.refused id={Id} status={Status}", id, (int)response.StatusCode);
        } catch (Exception exception) {
            LogFailure(LogLevel.Error, "login.failed", id, exception);
        }

        return null;
    }

    async Task<(bool Read, JsonNode Answer)> ReadAsync(object id, ScriptAccess access, string token, string path, CancellationToken ct) {
        try {
            using CancellationTokenSource call = Budget(ct);
            using HttpResponseMessage response = await SendAsync(HttpMethod.Get, Address(access, path), token, null, call.Token);
            (bool read, JsonNode answer) = await AnswerAsync(response, call.Token);
            if (!read)
                logger.LogWarning("event=script-request.read.refused id={Id} status={Status}", id, (int)response.StatusCode);
            return (read, answer);
        } catch (Exception exception) {
            LogFailure(LogLevel.Warning, "read.failed", id, exception);
            return default;
        }
    }

    async Task<(bool Read, JsonNode Answer)> AnswerAsync(HttpResponseMessage response, CancellationToken ct) {
        if (!response.IsSuccessStatusCode)
            return default;

        await using Stream stream = await response.Content.ReadAsStreamAsync(ct);
        using MemoryStream answer = new();
        byte[] chunk = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(chunk, ct)) > 0) {
            if (answer.Length + read > limits.AnswerBytes)
                return default;
            answer.Write(chunk, 0, read);
        }

        answer.Position = 0;
        return (true, ScriptJson.ReadAnswer(answer));
    }

    CancellationTokenSource Budget(CancellationToken ct) {
        CancellationTokenSource call = CancellationTokenSource.CreateLinkedTokenSource(ct);
        call.CancelAfter(limits.Call);
        return call;
    }

    async Task<HttpResponseMessage> SendAsync(HttpMethod method, Uri address, string token, HttpContent content, CancellationToken ct) {
        ct.ThrowIfCancellationRequested();
        using HttpRequestMessage request = new(method, address) {
            Version = HttpVersion.Version11, VersionPolicy = HttpVersionPolicy.RequestVersionExact, Content = content
        };
        if (token != null)
            request.Headers.Authorization = new("Bearer", token);
        request.Headers.Accept.Add(new("application/json"));
        request.Headers.UserAgent.Add(new("DiVoid", null));
        request.Options.Set(CancellableCallHandler.Cancellation, ct);
        return await http.Send<HttpResponseMessage>(request,
            new HttpOptions { FollowRedirects = false, CompletionOption = HttpCompletionOption.ResponseHeadersRead });
    }
}
