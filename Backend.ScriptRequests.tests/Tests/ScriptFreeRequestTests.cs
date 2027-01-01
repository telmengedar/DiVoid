using System.Linq.Expressions;
using System.Net;
using Backend.Models.Messages;
using Backend.Models.ScriptRequests;
using Backend.Services.ScriptRequests;
using Backend.tests.Fixtures;
using Microsoft.Extensions.DependencyInjection;
using Pooshit.Json;
using static Backend.tests.Fixtures.ApiAccesses;

namespace Backend.tests.Tests;

/// <summary>A free change from its request over the Yes to the message, through the host.</summary>
[TestFixture, Parallelizable]
public sealed class ScriptFreeRequestTests {
    const string Read = "secret-answer-content";

    static string Body(string access = "api", string reason = "release; undo: none", params ScriptStepParameters[] steps) =>
        Json.WriteString(new ScriptRequestParameters {
            Access = access, Reason = reason, Steps = steps.Length > 0 ? steps : [Call("POST", "/v1/items", "{\"a\":1}")]
        });

    static Task<(HttpStatusCode Status, string Body)> CreateAsync(ScriptRequestFixture fixture, string body) =>
        fixture.SendAsync(HttpMethod.Post, ScriptRequestFixture.Url(), fixture.AgentKey, body);

    static async Task<ScriptRequestDetails> WaitingAsync(ScriptRequestFixture fixture, params ScriptStepParameters[] steps) {
        (HttpStatusCode status, string body) = await CreateAsync(fixture, Body(steps: steps));
        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
        return Json.Read<ScriptRequestDetails>(body);
    }

    static Task<(HttpStatusCode Status, string Body)> YesAsync(ScriptRequestFixture fixture, long id, string? checksum, string? bearer = null) =>
        fixture.SendAsync(HttpMethod.Post, ScriptRequestFixture.Url(id.ToString(), "approval"), bearer ?? fixture.Token(fixture.ReleaserId),
            checksum == null ? null : Json.WriteString(new ScriptApproval { Checksum = checksum }));

    static async Task NothingStartedAsync(ScriptRequestFixture fixture, ApiStandIn api, long id) {
        Assert.That((await fixture.RowAsync(id)).State, Is.EqualTo(ScriptRequestState.Waiting));
        Assert.That(api.Requests, Is.Empty);
    }

    [TestCase(false), Parallelizable, Category("Unit")]
    [TestCase(true)]
    public async Task ApproveAsync_FreeChangeWithItsChecksum_SendsItOnceAndTellsTheResult(bool postgres) {
        using ApiStandIn api = new();
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(postgres, api: api);
        ScriptRequestDetails request = await WaitingAsync(fixture, Call("POST", "/v1/items", "{\"a\":1}"), Call("DELETE", "/v1/items/2"));

        (HttpStatusCode status, string body) = await YesAsync(fixture, request.Id, request.Checksum);
        ScriptRequest row = await fixture.WaitForAsync(request.Id, ScriptRequestState.Succeeded);

        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Succeeded));
        Assert.That(row.Output, Is.EqualTo("step 1: accepted with 200\nstep 2: accepted with 200"));
        Assert.That(row.ExitCode, Is.Null);
        Assert.That(api.Writes.Select(write => write.Method), Is.EqualTo(new[] { "POST", "DELETE" }));
        Message message = (await fixture.MessagesAsync()).Single();
        Assert.That(message.Body, Is.EqualTo(
            $"Script request {request.Id} was released.\nState: succeeded\nPage: /script-requests/{request.Id}"));
        Assert.That((await YesAsync(fixture, request.Id, request.Checksum)).Status, Is.EqualTo(HttpStatusCode.Conflict));
        Assert.That(api.Writes, Has.Length.EqualTo(2));
    }

    static ScriptStepParameters ChangeOfLength(int number, int length) {
        string path = $"/v1/specs/{number}";
        int values = length - path.Length - "value".Length - 4;
        return Change(path, $"\"{new string('<', values / 2)}\"", $"\"{new string('ü', values - values / 2)}\"", "value");
    }

    [TestCase(false), Parallelizable, Category("Unit")]
    [TestCase(true)]
    public async Task ApproveAsync_MostStepsOfTheGreatestLength_RunsThemAllAndShowsEverything(bool postgres) {
        using ApiStandIn api = new();
        ScriptStepParameters[] steps = Enumerable.Range(1, 50).Select(number => ChangeOfLength(number, 400)).ToArray();
        foreach (ScriptStepParameters step in steps)
            api.Records[step.Path] = $"{{\"value\":{step.Old}}}";
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(postgres, api: api);
        ScriptRequestDetails request = await WaitingAsync(fixture, steps);
        api.Requests.Clear();

        (HttpStatusCode status, string body) = await YesAsync(fixture, request.Id, request.Checksum);
        ScriptRequest row = await fixture.WaitForAsync(request.Id, ScriptRequestState.Succeeded);

        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
        Assert.That(steps.Sum(step => step.Path.Length + step.Old.Length + step.New.Length + step.Field[0].Length), Is.EqualTo(20_000));
        Assert.That(row.Output, Is.EqualTo(string.Join('\n', Enumerable.Range(1, 50).Select(number => $"step {number}: accepted with 200"))));
        Assert.That(api.Writes.Select(write => write.Target), Is.EqualTo(steps.Select(step => step.Path)));
        Assert.That(api.Requests, Has.Count.EqualTo(1 + 4 * 50));
        ScriptRequestDetails read = await fixture.ReadAsync(request.Id);
        Assert.That(read.Text, Is.EqualTo(request.Text));
        Assert.That(Json.Read<ScriptStep[]>(read.Text).Select(step => step.New), Is.EqualTo(steps.Select(step => step.New)));
        Assert.That(read.Output, Is.EqualTo(row.Output));
        Assert.That((await fixture.MessagesAsync()).Single().Body, Is.EqualTo(
            $"Script request {request.Id} was released.\nState: succeeded\nPage: /script-requests/{request.Id}"));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task CreateAsync_FreeChange_FreezesStepsAndTargetWithoutSecrets() {
        using ApiStandIn api = new();
        api.Records["/v1/items/1"] = "{\"a\":1}";
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(api: api);

        ScriptRequestDetails request = await WaitingAsync(fixture,
            Call("PATCH", "/v1/items/1", "{\"a\":2}", When("/v1/items/1", "value", "1", "a")));

        ScriptDeclaration declaration = Json.Read<ScriptDeclaration>(request.Declaration);
        ScriptStep step = Json.Read<ScriptStep[]>(request.Text).Single();
        Assert.That(request.Script, Is.EqualTo("api"));
        Assert.That(declaration.Kind, Is.EqualTo("http"));
        Assert.That(declaration.Target.Address, Is.EqualTo(api.Address));
        Assert.That(declaration.Target.Description, Is.EqualTo("stand-in"));
        Assert.That(declaration.Target.User, Is.EqualTo("operator"));
        Assert.That(declaration.Target.Paths, Is.Not.Empty);
        Assert.That(step.Form, Is.EqualTo("call"));
        Assert.That(step.Body, Is.EqualTo("{\"a\":2}"));
        Assert.That(step.Conditions.Single().OldValue, Is.True);
        Assert.That(step.KeepsWorking, Is.True);
        Assert.That(request.Checksum, Does.Match("^[0-9a-f]{64}$"));
        ScriptRequest row = await fixture.RowAsync(request.Id);
        Assert.That(row.Text + row.Declaration + row.Parameters, Does.Not.Contain("client-secret-value").And.Not.Contain("password-value"));
        Assert.That(api.Writes, Is.Empty);
        (HttpStatusCode status, string listed) = await fixture.SendAsync(HttpMethod.Get, ScriptRequestFixture.Url(), fixture.AgentKey);
        Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(listed, Does.Contain(request.Checksum));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task ApproveAsync_YesWithoutOrWithOtherChecksumStartsNothing_AndConflicts() {
        using ApiStandIn api = new();
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(api: api);
        ScriptRequestDetails request = await WaitingAsync(fixture);
        ScriptRequestDetails other = await WaitingAsync(fixture, Call("POST", "/v1/items", "{\"a\":2}"));

        foreach (string? checksum in new[] { null, "", other.Checksum, request.Checksum.ToUpperInvariant() }) {
            (HttpStatusCode status, string body) = await YesAsync(fixture, request.Id, checksum);

            Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), body);
            Assert.That(body, Does.Contain("script_request_checksum"));
        }

        await NothingStartedAsync(fixture, api, request.Id);
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task ApproveAsync_ChangedTargetStartsNothing_AndConflicts() {
        using ApiStandIn api = new();
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(api: api);
        ScriptRequestDetails request = await WaitingAsync(fixture);
        fixture.Services.GetRequiredService<ScriptRequestOptions>().Access["api"].User = "somebody-else";

        (HttpStatusCode status, string body) = await YesAsync(fixture, request.Id, request.Checksum);

        Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), body);
        Assert.That(body, Does.Contain("script_request_target_changed"));
        await NothingStartedAsync(fixture, api, request.Id);
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task ApproveAsync_ApiKeyCannotApproveFreeChange_IsForbidden() {
        using ApiStandIn api = new();
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(api: api);
        ScriptRequestDetails request = await WaitingAsync(fixture);
        string adminKey = await fixture.AddKeyAsync(fixture.ReleaserId, "admin", "write", "read");

        (HttpStatusCode status, string body) = await YesAsync(fixture, request.Id, request.Checksum, adminKey);

        Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden), body);
        await NothingStartedAsync(fixture, api, request.Id);
    }

    [TestCase("mysql"), Parallelizable, Category("Unit")]
    [TestCase("")]
    public async Task ApproveAsync_UnknownKindNeverStarts_ButCanBeRefused(string kind) {
        using ApiStandIn api = new();
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(api: api);
        ScriptRequestDetails request = await WaitingAsync(fixture);
        ScriptDeclaration declaration = Json.Read<ScriptDeclaration>(request.Declaration);
        declaration.Kind = kind;
        string written = Json.WriteString(declaration);
        await fixture.Database.Update<ScriptRequest>().Set(r => r.Declaration == written).Where(r => r.Id == request.Id).ExecuteAsync();
        string checksum = (await fixture.ReadAsync(request.Id)).Checksum;

        (HttpStatusCode status, string body) = await YesAsync(fixture, request.Id, checksum);

        Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), body);
        Assert.That(body, Does.Contain("script_request_unknown_kind"));
        await NothingStartedAsync(fixture, api, request.Id);
        Assert.That((await fixture.RefuseAsync(request.Id, fixture.Token(fixture.ReleaserId))).Status, Is.EqualTo(HttpStatusCode.OK));
    }

    [Test, Parallelizable, Category("Unit")]
    [Description("The first stage resolves every declared parameter before it takes the slot.")]
    public async Task CreateAsync_DeclarationOfAFreeChangeCannotStartInTheFirstStage_HasAParameterWithoutValue() {
        using ApiStandIn api = new();
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(api: api);

        ScriptRequestDetails request = await WaitingAsync(fixture);

        ScriptDeclaration declaration = Json.Read<ScriptDeclaration>(request.Declaration);
        Assert.That(declaration.Parameters, Is.Not.Empty);
        Assert.That(declaration.GithubToken, Is.False);
        Assert.That(() => declaration.Parameters.Select(parameter => request.Parameters[parameter.Name]).ToArray(),
            Throws.InstanceOf<KeyNotFoundException>());
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task CreateAsync_AccessNamedLikeAKnownScriptIsRefused_AtStart() {
        using ApiStandIn api = new();
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(settings: Settings(api, "promote"), api: api);

        (HttpStatusCode status, string body) = await CreateAsync(fixture, Body("promote"));

        Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), body);
        Assert.That(body, Does.Contain("Unknown access 'promote'"));
        Assert.That(fixture.Logs.Entries.Where(entry => entry.Fields.TryGetValue("Reason", out object? reason) &&
                                                        Equals(reason, "name_of_a_known_script")), Is.Not.Empty);
        Assert.That((await CreateAsync(fixture, Body())).Status, Is.EqualTo(HttpStatusCode.OK));
    }

    [TestCase("Paths:12:Requires:0", "bookingKey"), Parallelizable, Category("Unit")]
    [TestCase("Paths:12:Require", "bookingKey")]
    [TestCase("Paths:12:Require", "")]
    [TestCase("Paths:12:Require:0:Name", "bookingKey")]
    [TestCase("Paths:12:Note:0", "text")]
    [TestCase("Paths:11:RequireOldValue", "true")]
    [TestCase("Path:0:Method", "GET")]
    public async Task CreateAsync_AccessWrittenInAWayNotUnderstood_IsLeftOut(string key, string value) {
        using ApiStandIn api = new();
        Dictionary<string, string?> settings = Settings(api);
        settings.Remove("Scripts:Access:api:Paths:12:Require:0");
        settings[$"Scripts:Access:api:{key}"] = value;
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(settings: settings);

        Assert.That(fixture.Logs.Entries.Where(entry => entry.Fields.TryGetValue("Reason", out object? logged) &&
                                                        Equals(logged, "configuration_not_understood")), Is.Not.Empty);
        Assert.That((await CreateAsync(fixture, Body())).Body, Does.Contain("Unknown access"));
    }

    [TestCase("Paths:0:ValueField", "topic"), Parallelizable, Category("Unit")]
    [TestCase("Paths:0:Values:0", "a")]
    [TestCase("Paths:0:NegativeField", "amount")]
    [TestCase("Paths:0:NegativeRequiresTrue", "exact")]
    public async Task CreateAsync_AccessWithHalfALimit_IsLeftOut(string key, string value) {
        using ApiStandIn api = new();
        Dictionary<string, string?> settings = new() { [$"Scripts:Access:api:{key}"] = value };
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(settings: settings, api: api);

        Assert.That(fixture.Logs.Entries.Where(entry => entry.Fields.TryGetValue("Reason", out object? logged) &&
                                                        Equals(logged, "limit_incomplete")), Is.Not.Empty);
        Assert.That((await CreateAsync(fixture, Body())).Body, Does.Contain("Unknown access"));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task GetAsync_ChecksumOfAFreeChange_CoversEverythingFrozen() {
        using ApiStandIn api = new();
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(api: api);
        ScriptRequestDetails request = await WaitingAsync(fixture);
        long id = request.Id;
        string declaration = request.Declaration.Replace("stand-in", "another target");
        string text = request.Text.Replace("/v1/items", "/v1/other");
        Assert.That(declaration, Is.Not.EqualTo(request.Declaration));
        Assert.That(text, Is.Not.EqualTo(request.Text));
        Expression<Func<ScriptRequest, bool>>[] changes = [
            r => r.Script == "another", r => r.Text == text, r => r.Declaration == declaration, r => r.Parameters == "{\"a\":\"b\"}",
            r => r.Link == "https://example.org", r => r.Reason == "another reason", r => r.RequesterId == 4711,
            r => r.Subject == "another subject"
        ];
        List<string> checksums = [request.Checksum];

        foreach (Expression<Func<ScriptRequest, bool>> change in changes) {
            await fixture.Database.Update<ScriptRequest>().Set(change).Where(r => r.Id == id).ExecuteAsync();
            checksums.Add((await fixture.ReadAsync(id)).Checksum);
        }

        Assert.That(checksums, Is.Unique.And.Count.EqualTo(9));
    }

    [TestCase("Kind", "mysql", "unknown_kind"), Parallelizable, Category("Unit")]
    [TestCase("Address", "http://localhost:1", "address_is_no_https_origin")]
    [TestCase("Address", "https://localhost:1/api", "address_is_no_https_origin")]
    [TestCase("Address", "https://user@localhost:1", "address_is_no_https_origin")]
    [TestCase("TokenAddress", "http://localhost:1/token", "token_address_is_not_https")]
    [TestCase("ClientSecret", "", "client_missing")]
    public async Task CreateAsync_AccessNotFit_IsLeftOut(string key, string value, string reason) {
        using ApiStandIn api = new();
        Dictionary<string, string?> settings = new() { [$"Scripts:Access:api:{key}"] = value };
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(settings: settings, api: api);

        Assert.That(fixture.Logs.Entries.Where(entry => entry.Fields.TryGetValue("Reason", out object? logged) && Equals(logged, reason)),
            Is.Not.Empty);
        Assert.That((await CreateAsync(fixture, Body())).Body, Does.Contain("Unknown access"));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task CreateAsync_WithoutAccess_RefusesFreeChangesAndKeepsKnownScripts() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();

        Assert.That((await CreateAsync(fixture, Body())).Status, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That((await fixture.PromoteAsync()).Status, Is.EqualTo(HttpStatusCode.OK));
    }

    [TestCase("{\"script\":\"promote\",\"access\":\"api\",\"reason\":\"r\"}"), Parallelizable, Category("Unit")]
    [TestCase("{\"parameters\":{},\"steps\":[],\"reason\":\"r\"}")]
    public async Task CreateAsync_PartsOfBoth_AreRefused(string body) {
        using ApiStandIn api = new();
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(api: api);

        (HttpStatusCode status, string answer) = await CreateAsync(fixture, body);

        Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), answer);
        Assert.That(answer, Does.Contain("not both"));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task CreateAsync_ReasonOrSubjectNotShowable_IsRefused() {
        using ApiStandIn api = new();
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(api: api);

        (HttpStatusCode foreign, string foreignBody) = await CreateAsync(fixture, Body(reason: "ok \u202e"));
        (HttpStatusCode longer, string longerBody) = await CreateAsync(fixture, Body(reason: new string('r', 1001)));
        (HttpStatusCode subject, string subjectBody) = await CreateAsync(fixture,
            "{\"access\":\"api\",\"reason\":\"r\",\"subject\":\"\\u0430\",\"steps\":[{\"method\":\"POST\",\"path\":\"/v1/items\"}]}");

        Assert.That(foreign, Is.EqualTo(HttpStatusCode.BadRequest), foreignBody);
        Assert.That(foreignBody, Does.Contain("The reason may only hold"));
        Assert.That(longer, Is.EqualTo(HttpStatusCode.BadRequest), longerBody);
        Assert.That(subject, Is.EqualTo(HttpStatusCode.BadRequest), subjectBody);
        Assert.That((await CreateAsync(fixture, Body(reason: new string('r', 1000)))).Status, Is.EqualTo(HttpStatusCode.OK));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task ApproveAsync_GermanPunctuation_IsComparedAndSentAsItStands() {
        const string option = "Egal \u2013 Umzug m\u00f6glich";
        using ApiStandIn api = new();
        api.Records["/v1/items/1"] = $"{{\"a\":\"{option}\"}}";
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(api: api);
        (HttpStatusCode created, string answer) = await CreateAsync(fixture, Json.WriteString(new ScriptRequestParameters {
            Access = "api", Reason = "\u201eUmzug\u201c \u2013 5 \u20ac", Subject = "\u00a7 4 \u2026",
            Steps = [Call("PATCH", "/v1/items/1", $"{{\"a\":\"{option}\"}}", When("/v1/items/1", "value", $"\"{option}\"", "a"))]
        }));
        Assert.That(created, Is.EqualTo(HttpStatusCode.OK), answer);
        ScriptRequestDetails request = Json.Read<ScriptRequestDetails>(answer);

        await YesAsync(fixture, request.Id, request.Checksum);
        ScriptRequest row = await fixture.WaitForAsync(request.Id, ScriptRequestState.Succeeded);

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Succeeded), row.Output);
        Assert.That(api.Writes.Single().Body, Is.EqualTo($"{{\"a\":\"{option}\"}}"));
        Assert.That(request.Reason, Is.EqualTo("\u201eUmzug\u201c \u2013 5 \u20ac"));
        Assert.That(request.Subject, Is.EqualTo("\u00a7 4 \u2026"));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task FinishAsync_AnswerContentIsNotStoredOrSent_NorLogged() {
        using ApiStandIn api = new();
        api.Records["/v1/items/1"] = $"{{\"a\":1,\"hidden\":\"{Read}\"}}";
        api.Behaviour = request => request.Method == "POST" && request.Target == "/v1/items" ? new(400, $"{{\"error\":\"{Read}\"}}") : null;
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(api: api);
        ScriptRequestDetails request = await WaitingAsync(fixture, Call("POST", "/v1/items", "{}", When("/v1/items/1", "value", "1", "a")));

        await YesAsync(fixture, request.Id, request.Checksum);
        ScriptRequest row = await fixture.WaitForAsync(request.Id, ScriptRequestState.Failed);

        Assert.That(row.Output, Is.EqualTo("step 1: refused with 400"));
        Assert.That(api.Writes, Has.Length.EqualTo(1));
        string told = row.Output + (await fixture.MessagesAsync()).Single().Body +
                      string.Join('|', fixture.Logs.Entries.Select(entry => string.Join('|', entry.Fields.Values) + entry.Exception));
        Assert.That(told, Does.Not.Contain(Read).And.Not.Contain(ApiStandIn.AccessToken).And.Not.Contain("client-secret-value")
            .And.Not.Contain("password-value"));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task StopAsync_StoppedDuringACallIsUnknown_AndTold() {
        using ApiStandIn api = new();
        api.Behaviour = request => request.Target == "/v1/items" ? new(Hang: true) : null;
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(api: api);
        ScriptRequestDetails request = await WaitingAsync(fixture);
        await YesAsync(fixture, request.Id, request.Checksum);
        for (int attempt = 0; attempt < 500 && api.Writes.Length == 0; attempt++)
            await Task.Delay(20);
        Assert.That(api.Writes, Has.Length.EqualTo(1));
        Assert.That((await fixture.RowAsync(request.Id)).Output, Is.EqualTo("step 1: is being sent"));

        await fixture.StopAsync();

        ScriptRequest row = await fixture.RowAsync(request.Id);
        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Unknown));
        Assert.That(row.Output, Is.EqualTo("step 1: no answer, it may have been done"));
        Assert.That((await fixture.MessagesAsync()).Single().Body, Does.Contain("Look at the target before asking again."));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task ApproveAsync_RedirectIsNotFollowed_ForCallsAndReads() {
        using ApiStandIn api = new();
        api.Records["/v1/items/1"] = "{\"a\":1}";
        api.Records["/v1/items/2"] = "{\"a\":1}";
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(api: api);
        ScriptRequestDetails call = await WaitingAsync(fixture, Call("POST", "/v1/items/1", "{}"));
        ScriptRequestDetails read = await WaitingAsync(fixture, Call("POST", "/v1/items", "{}", When("/v1/items/1", "value", "1", "a")));
        api.Requests.Clear();
        api.Behaviour = request => request.Target == "/v1/items/1" ? new(307, Location: "/v1/items/2") : null;

        await YesAsync(fixture, call.Id, call.Checksum);
        ScriptRequest called = await fixture.WaitForAsync(call.Id, ScriptRequestState.Unknown);
        await YesAsync(fixture, read.Id, read.Checksum);
        ScriptRequest refused = await fixture.WaitForAsync(read.Id, ScriptRequestState.Failed);

        Assert.That(called.Output, Is.EqualTo("step 1: answered 307 and may have been done"));
        Assert.That(refused.Output, Does.Contain("nothing sent"));
        Assert.That(api.Requests.Count(request => request.Target == "/v1/items/1"), Is.EqualTo(2));
        Assert.That(api.Requests.Select(request => request.Target), Does.Not.Contain("/v1/items/2"));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task ApproveAsync_TimeLimitCancelsTheCallItself_ThroughTheModule() {
        using ApiStandIn api = new();
        api.Behaviour = request => request.Target == "/v1/items" ? new(Hang: true) : null;
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(api: api,
            limits: new CallLimits { Call = TimeSpan.FromSeconds(1) });
        ScriptRequestDetails request = await WaitingAsync(fixture);

        await YesAsync(fixture, request.Id, request.Checksum);
        ScriptRequest row = await fixture.WaitForAsync(request.Id, ScriptRequestState.Unknown);

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Unknown));
        Assert.That(await Task.WhenAny(api.Abandoned.Task, Task.Delay(10000)), Is.SameAs(api.Abandoned.Task));
    }

    [TestCase(false), Parallelizable, Category("Unit")]
    [TestCase(true)]
    public async Task ExpireAsync_LostRunOfAFreeChange_KeepsItsProgress(bool postgres) {
        using ApiStandIn api = new();
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(postgres, expiryWorker: false, api: api);
        ScriptRequestDetails request = await WaitingAsync(fixture);
        IScriptRequestService requests = fixture.Services.GetRequiredService<IScriptRequestService>();
        Assert.That(await requests.NoteAsync(request.Id, "too early"), Is.False);
        DateTime since = fixture.Clock.GetUtcNow().UtcDateTime - TimeSpan.FromMinutes(12);
        long releaser = fixture.ReleaserId;
        await fixture.Database.Update<ScriptRequest>()
            .Set(r => r.State == ScriptRequestState.Running, r => r.DecidedBy == releaser, r => r.DecidedAt == since)
            .Where(r => r.Id == request.Id).ExecuteAsync();
        Assert.That(await requests.NoteAsync(request.Id, "step 1: is being sent"), Is.True);

        await requests.ExpireAsync(default);

        ScriptRequest row = await fixture.RowAsync(request.Id);
        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Unknown));
        Assert.That(row.Output, Is.EqualTo("step 1: is being sent"));
        Assert.That((await fixture.MessagesAsync()).Single().Body, Is.EqualTo(
            $"Script request {request.Id} was released.\nState: unknown\nLook at the target before asking again.\nPage: /script-requests/{request.Id}"));
    }
}
