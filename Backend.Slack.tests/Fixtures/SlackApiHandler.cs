using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Pooshit.Json;

namespace Backend.tests.Fixtures;

/// <summary>Stands in for the Slack Web API and records every call.</summary>
public sealed class SlackApiHandler : HttpMessageHandler {
    readonly ConcurrentQueue<(string Method, string Query, string Authorization)> calls = new();

    readonly ConcurrentQueue<string> posts = new();

    /// <summary>The timestamp <c>chat.postMessage</c> confirms.</summary>
    public const string PostedTs = "1700000100.000001";

    /// <summary>The bodies of the posted messages in the order they arrived.</summary>
    public string[] Posts => posts.ToArray();

    readonly ConcurrentQueue<string> openings = new();

    /// <summary>The bodies of the requests to open a direct conversation in the order they arrived.</summary>
    public string[] Openings => openings.ToArray();

    /// <summary>The calls in the order they arrived.</summary>
    public (string Method, string Query, string Authorization)[] Calls => calls.ToArray();

    /// <summary>The users <c>users.info</c> knows.</summary>
    public ConcurrentDictionary<string, Dictionary<string, object>> Users { get; } = new();

    /// <summary>The conversations <c>conversations.info</c> knows.</summary>
    public ConcurrentDictionary<string, Dictionary<string, object>> Channels { get; } = new();

    /// <summary>Replaces the answer of a method, keyed by method name.</summary>
    public ConcurrentDictionary<string, Func<CancellationToken, Task<HttpResponseMessage>>> Overrides { get; } = new();

    /// <summary>Builds an answer with a JSON body.</summary>
    /// <param name="body">The response fields.</param>
    /// <param name="status">The response status.</param>
    /// <returns>The response.</returns>
    public static HttpResponseMessage Answer(Dictionary<string, object> body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(Json.WriteString(body), Encoding.UTF8, "application/json") };

    /// <summary>Lets a method answer with a Slack error code.</summary>
    /// <param name="method">The method name.</param>
    /// <param name="error">The Slack error code.</param>
    public void Fail(string method, string error) =>
        Overrides[method] = _ => Task.FromResult(Answer(new Dictionary<string, object> { ["ok"] = false, ["error"] = error }));

    /// <inheritdoc />
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
        string method = request.RequestUri!.AbsolutePath.Split('/')[^1];
        string query = request.RequestUri.Query.TrimStart('?');
        calls.Enqueue((method, query, request.Headers.Authorization?.ToString() ?? ""));
        if (method == "chat.postMessage")
            posts.Enqueue(await request.Content!.ReadAsStringAsync(cancellationToken));
        if (method == "conversations.open")
            openings.Enqueue(await request.Content!.ReadAsStringAsync(cancellationToken));
        if (Overrides.TryGetValue(method, out Func<CancellationToken, Task<HttpResponseMessage>>? replaced))
            return await replaced(cancellationToken);
        string argument = query.Split('=')[^1];
        return method switch {
            "auth.test" => Answer(new Dictionary<string, object> { ["ok"] = true, ["team_id"] = SlackFixture.OwnTeam, ["user_id"] = SlackFixture.BotUser }),
            "users.info" => Found("user", Users, argument, "user_not_found"),
            "conversations.info" => Found("channel", Channels, argument, "channel_not_found"),
            "chat.postMessage" => Answer(new Dictionary<string, object> { ["ok"] = true, ["ts"] = PostedTs }),
            "conversations.open" => Answer(new Dictionary<string, object> {
                ["ok"] = true, ["channel"] = new Dictionary<string, object> { ["id"] = DirectConversation(openings.Last()) }
            }),
            "users.conversations" => Answer(new Dictionary<string, object> { ["ok"] = true, ["channels"] = Array.Empty<object>() }),
            "users.list" => Answer(new Dictionary<string, object> { ["ok"] = true, ["members"] = Array.Empty<object>() }),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound)
        };
    }

    static string DirectConversation(string opening) => "D" + Json.Read<Dictionary<string, object>>(opening)["users"];

    static HttpResponseMessage Found(string field, ConcurrentDictionary<string, Dictionary<string, object>> known, string id, string error) =>
        known.TryGetValue(id, out Dictionary<string, object>? value)
            ? Answer(new Dictionary<string, object> { ["ok"] = true, [field] = value })
            : Answer(new Dictionary<string, object> { ["ok"] = false, ["error"] = error });
}
