using System.Net;
using Backend.Models.ScriptRequests;
using Backend.tests.Fixtures;
using Microsoft.Extensions.DependencyInjection;
using Pooshit.Json;
using Pooshit.Ocelot.Tokens;
using static Backend.tests.Fixtures.ApiAccesses;

namespace Backend.tests.Tests;

/// <summary>The reads of the steps when a free change is asked for.</summary>
[TestFixture, Parallelizable]
public sealed class ScriptCreateCheckTests {
    static Task<(HttpStatusCode Status, string Body)> CreateAsync(ScriptRequestFixture fixture, params ScriptStepParameters[] steps) =>
        CreateAsAsync(fixture, fixture.AgentKey, steps);

    static Task<(HttpStatusCode Status, string Body)> CreateAsAsync(ScriptRequestFixture fixture, string key,
        params ScriptStepParameters[] steps) => fixture.SendAsync(HttpMethod.Post, ScriptRequestFixture.Url(), key,
        Json.WriteString(new ScriptRequestParameters { Access = "api", Reason = "release", Steps = steps }));

    static ScriptStepParameters Conditioned(string value = "1") =>
        Call("POST", "/v1/items", "{}", When("/v1/items/1", "value", value, "a"));

    static Task<long> StoredAsync(ScriptRequestFixture fixture) =>
        fixture.Database.Load<ScriptRequest>(DB.Count()).ExecuteScalarAsync<long>();

    static string[] Sent(ApiStandIn api) => api.Requests.Select(request => $"{request.Method} {request.Target}").ToArray();

    static ApiStandIn Api() {
        ApiStandIn api = new();
        api.Records["/v1/items/1"] = "{\"a\":1}";
        return api;
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task CreateAsync_StepsNotFitting_AreAllNamedAndNothingIsStored() {
        using ApiStandIn api = Api();
        api.Records["/v1/specs/1"] = "{\"a\":1}";
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(api: api);

        (HttpStatusCode status, string body) = await CreateAsync(fixture, Conditioned("2"), Conditioned(),
            Change("/v1/specs/1", "7", "8", "a"));

        Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), body);
        Assert.That(body, Does.Contain("script_request_condition").And.Contain("could not be read: 1, 3.")
            .And.Contain("before the first step is sent"));
        Assert.That(Sent(api), Is.EqualTo(new[] { "POST /token", "GET /v1/items/1", "GET /v1/items/1", "GET /v1/specs/1" }));
        Assert.That(await StoredAsync(fixture), Is.Zero);
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task CreateAsync_OnlyAChangedFieldNotFitting_IsRefused() {
        using ApiStandIn api = new();
        api.Records["/v1/specs/1"] = "{\"a\":1}";
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(api: api);

        (HttpStatusCode status, string body) = await CreateAsync(fixture, Change("/v1/specs/1", null, "8", "a"));

        Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), body);
        Assert.That(body, Does.Contain("could not be read: 1."));
        Assert.That(await StoredAsync(fixture), Is.Zero);
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task CreateAsync_ConditionOnTheEffectOfAnEarlierStepThroughAnotherPath_IsRefused() {
        using ApiStandIn api = new();
        api.Records["/v1/items"] = "[{}]";
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(api: api);

        (HttpStatusCode status, string body) = await CreateAsync(fixture, Call("POST", "/v1/items/1", "{}"),
            Call("DELETE", "/v1/items/2", null, When("/v1/items", "count", "2")));

        Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), body);
        Assert.That(body, Does.Contain("could not be read: 2."));
        Assert.That(api.Writes, Is.Empty);
        Assert.That(await StoredAsync(fixture), Is.Zero);
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task CreateAsync_EveryStepFits_IsCreatedAndOnlyRead() {
        using ApiStandIn api = Api();
        api.Records["/v1/specs/1"] = "{}";
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(api: api);

        (HttpStatusCode status, string body) = await CreateAsync(fixture, Conditioned(), Change("/v1/specs/1", null, "8", "a"));

        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
        Assert.That(fixture.Logs.Entries.Single(entry => entry.Fields.ContainsKey("Result")).Fields["Result"], Is.EqualTo("fits"));
        Assert.That(Sent(api), Is.EqualTo(new[] { "POST /token", "GET /v1/items/1", "GET /v1/specs/1" }));
        Assert.That(await StoredAsync(fixture), Is.EqualTo(1));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task CreateAsync_NothingToCheck_DoesNotReachTheTarget() {
        using ApiStandIn api = new();
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(api: api);

        (HttpStatusCode status, string body) = await CreateAsync(fixture, Call("POST", "/v1/items", "{}"), Call("DELETE", "/v1/items/2"));

        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
        Assert.That(api.Requests, Is.Empty);
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task CreateAsync_NoLogin_IsUncheckedAndNotStored() {
        using ApiStandIn api = Api();
        api.Behaviour = request => request.Target == "/token" ? new(401) : null;
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(api: api);

        (HttpStatusCode status, string body) = await CreateAsync(fixture, Conditioned());

        Assert.That(status, Is.EqualTo(HttpStatusCode.ServiceUnavailable), body);
        Assert.That(body, Does.Contain("script_request_unchecked"));
        Assert.That(Sent(api), Is.EqualTo(new[] { "POST /token" }));
        Assert.That(await StoredAsync(fixture), Is.Zero);
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task CreateAsync_TargetTooSlow_IsUncheckedAndNotStored() {
        using ApiStandIn api = new();
        api.Behaviour = request => request.Method == "GET" ? new(Hang: true) : null;
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(api: api,
            limits: new CallLimits { Check = TimeSpan.FromSeconds(3) });

        (HttpStatusCode status, string body) = await CreateAsync(fixture, Conditioned(), Conditioned());

        Assert.That(status, Is.EqualTo(HttpStatusCode.ServiceUnavailable), body);
        Assert.That(body, Does.Contain("script_request_unchecked"));
        Assert.That(Sent(api), Is.EqualTo(new[] { "POST /token", "GET /v1/items/1" }));
        Assert.That(await StoredAsync(fixture), Is.Zero);
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task CreateAsync_MoreChecksThanADayAllows_AreRefusedWithoutReading() {
        using ApiStandIn api = Api();
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(api: api);
        Assert.That((await CreateAsync(fixture, Call("POST", "/v1/items"))).Status, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await CreateAsync(fixture, Conditioned())).Status, Is.EqualTo(HttpStatusCode.OK));
        api.Behaviour = request => request.Target == "/token" ? new(401) : null;
        Assert.That((await CreateAsync(fixture, Conditioned())).Status, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
        api.Behaviour = _ => null;
        for (int i = 0; i < 28; i++)
            Assert.That((await CreateAsync(fixture, Conditioned("2"))).Status, Is.EqualTo(HttpStatusCode.Conflict));
        int before = api.Requests.Count;

        (HttpStatusCode status, string body) = await CreateAsync(fixture, Conditioned());

        Assert.That(status, Is.EqualTo(HttpStatusCode.TooManyRequests), body);
        Assert.That(body, Does.Contain("script_request_checks"));
        Assert.That(api.Requests, Has.Count.EqualTo(before));
        Assert.That(await StoredAsync(fixture), Is.EqualTo(2));
        Assert.That((await CreateAsync(fixture, Call("POST", "/v1/items"))).Status, Is.EqualTo(HttpStatusCode.OK));
        fixture.Clock.Advance(TimeSpan.FromHours(24) - TimeSpan.FromSeconds(1));
        Assert.That((await CreateAsync(fixture, Conditioned("2"))).Status, Is.EqualTo(HttpStatusCode.TooManyRequests));
        fixture.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.That((await CreateAsync(fixture, Conditioned("2"))).Status, Is.EqualTo(HttpStatusCode.Conflict));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task CreateAsync_ChecksOfAnotherRequester_AreCountedApart() {
        using ApiStandIn api = Api();
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(api: api);
        string other = await fixture.AddKeyAsync(await fixture.AddUserAsync("other", "write"), "write");
        for (int i = 0; i < 30; i++)
            Assert.That((await CreateAsync(fixture, Conditioned("2"))).Status, Is.EqualTo(HttpStatusCode.Conflict));
        Assert.That((await CreateAsync(fixture, Conditioned())).Status, Is.EqualTo(HttpStatusCode.TooManyRequests));

        (HttpStatusCode status, string body) = await CreateAsAsync(fixture, other, Conditioned());

        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task CreateAsync_RefusedCheck_TellsAndLogsNoContent() {
        using ApiStandIn api = new();
        api.Records["/v1/items/1"] = "{\"hiddenfield\":\"read-content\"}";
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(api: api);

        (HttpStatusCode status, string body) = await CreateAsync(fixture,
            Call("POST", "/v1/items", "{}", When("/v1/items/1", "value", "\"wanted-content\"", "hiddenfield")),
            Call("POST", "/v1/items", "{}", When("/v1/items/missing", "value", "1", "hiddenfield")));

        Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), body);
        IReadOnlyDictionary<string, object?> check = fixture.Logs.Entries.Single(entry => entry.Fields.ContainsKey("Result")).Fields;
        Assert.That(check["RequesterId"], Is.EqualTo(fixture.AgentId));
        Assert.That(check["Access"], Is.EqualTo("api"));
        Assert.That(check["Result"], Is.EqualTo("unfit"));
        string told = body + string.Join('|', fixture.Logs.Entries.Select(entry => string.Join('|', entry.Fields.Values) + entry.Exception));
        Assert.That(told, Does.Not.Contain("read-content").And.Not.Contain("wanted-content").And.Not.Contain("hiddenfield")
            .And.Not.Contain("/v1/items").And.Not.Contain(ApiStandIn.AccessToken).And.Not.Contain("client-secret-value")
            .And.Not.Contain("password-value"));
    }

    static async Task<Task<(HttpStatusCode Status, string Body)>> HeldAsync(ScriptRequestFixture fixture, ApiStandIn api,
        ManualResetEventSlim release) {
        api.Behaviour = request => {
            if (request.Method == "GET")
                release.Wait(TimeSpan.FromMinutes(1));
            return null;
        };
        Task<(HttpStatusCode Status, string Body)> held = CreateAsync(fixture, Conditioned());
        for (int attempt = 0; attempt < 500 && !api.Requests.Any(request => request.Method == "GET"); attempt++)
            await Task.Delay(20);
        Assert.That(api.Requests.Count(request => request.Method == "GET"), Is.EqualTo(1));
        return held;
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task CreateAsync_WhileAnotherIsChecked_IsUncheckedWithoutReadingOrCounting() {
        using ApiStandIn api = Api();
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(api: api);
        string other = await fixture.AddKeyAsync(await fixture.AddUserAsync("other", "write"), "write");
        using ManualResetEventSlim release = new();
        Task<(HttpStatusCode Status, string Body)> held = await HeldAsync(fixture, api, release);
        int before = api.Requests.Count;

        (HttpStatusCode Status, string Body)[] refused = await Task.WhenAll(
            Enumerable.Range(0, 30).Select(_ => CreateAsAsync(fixture, other, Conditioned())));

        Assert.That(refused.Select(answer => answer.Status), Is.All.EqualTo(HttpStatusCode.ServiceUnavailable));
        Assert.That(refused[0].Body, Does.Contain("script_request_unchecked").And.Contain("Another check of steps is running"));
        Assert.That(api.Requests, Has.Count.EqualTo(before));
        release.Set();
        Assert.That((await held).Status, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await CreateAsAsync(fixture, other, Conditioned())).Status, Is.EqualTo(HttpStatusCode.OK));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task CreateAsync_ParallelAtTheLastCheck_DoesNotExceedTheLimit() {
        using ApiStandIn api = Api();
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(api: api);
        for (int i = 0; i < 29; i++)
            Assert.That((await CreateAsync(fixture, Conditioned("2"))).Status, Is.EqualTo(HttpStatusCode.Conflict));
        api.Requests.Clear();
        using ManualResetEventSlim release = new();
        Task<(HttpStatusCode Status, string Body)> held = await HeldAsync(fixture, api, release);

        (HttpStatusCode Status, string Body)[] parallel = await Task.WhenAll(
            Enumerable.Range(0, 10).Select(_ => CreateAsync(fixture, Conditioned())));

        release.Set();
        Assert.That((await held).Status, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(parallel.Select(answer => answer.Status), Is.All.EqualTo(HttpStatusCode.ServiceUnavailable));
        Assert.That(api.Requests.Count(request => request.Method == "GET"), Is.EqualTo(1));
        Assert.That((await CreateAsync(fixture, Conditioned())).Status, Is.EqualTo(HttpStatusCode.TooManyRequests));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task CreateAsync_TargetNotAnswering_DoesNotHoldBackOtherWrites() {
        using ApiStandIn api = Api();
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(api: api);
        using ManualResetEventSlim release = new();
        Task<(HttpStatusCode Status, string Body)> held = await HeldAsync(fixture, api, release);

        (HttpStatusCode status, string body) = await CreateAsync(fixture, Call("POST", "/v1/items"));

        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
        Assert.That(held.IsCompleted, Is.False);
        release.Set();
        Assert.That((await held).Status, Is.EqualTo(HttpStatusCode.OK));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task ConfigureServices_LimitsOfTheModule_GiveACheckTwentySeconds() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();

        CallLimits limits = fixture.Services.GetRequiredService<CallLimits>();

        Assert.That(limits.Check, Is.EqualTo(TimeSpan.FromSeconds(20)));
    }

    [TestCase("/token", "login.refused"), Parallelizable, Category("Unit")]
    [TestCase("/v1/items/1", "read.refused")]
    public async Task CreateAsync_FailedLoginOrRead_LogsItUnderTheCheck(string failing, string line) {
        using ApiStandIn api = Api();
        api.Behaviour = request => request.Target == failing ? new(401) : null;
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(api: api);

        await CreateAsync(fixture, Conditioned());

        IReadOnlyDictionary<string, object?> check = fixture.Logs.Entries.Single(entry => entry.Fields.ContainsKey("Result")).Fields;
        IReadOnlyDictionary<string, object?> cause = fixture.Logs.Entries.Single(entry =>
            entry.Fields.GetValueOrDefault("{OriginalFormat}") is string format && format.Contains(line)).Fields;
        Assert.That(cause["Id"], Is.EqualTo(check["Check"]));
        Assert.That(check["Result"], Is.EqualTo(failing == "/token" ? "unchecked" : "unfit"));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task CreateAsync_TwoChecks_AreLoggedUnderDifferentValues() {
        using ApiStandIn api = Api();
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(api: api);

        await CreateAsync(fixture, Conditioned());
        await CreateAsync(fixture, Conditioned());

        object?[] checks = fixture.Logs.Entries.Where(entry => entry.Fields.ContainsKey("Result"))
            .Select(entry => entry.Fields["Check"]).ToArray();
        Assert.That(checks, Has.Length.EqualTo(2).And.Unique);
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task ApproveAsync_ConditionNoLongerFits_SendsNothing() {
        using ApiStandIn api = Api();
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(api: api);
        (HttpStatusCode created, string body) = await CreateAsync(fixture, Conditioned());
        Assert.That(created, Is.EqualTo(HttpStatusCode.OK), body);
        ScriptRequestDetails request = Json.Read<ScriptRequestDetails>(body);
        api.Records["/v1/items/1"] = "{\"a\":2}";

        await fixture.ApproveAsync(request.Id, fixture.Token(fixture.ReleaserId), request.Checksum);
        ScriptRequest row = await fixture.WaitForAsync(request.Id, ScriptRequestState.Failed);

        Assert.That(row.Output, Is.EqualTo("step 1: the condition does not fit or could not be read; nothing sent"));
        Assert.That(api.Writes, Is.Empty);
    }
}
