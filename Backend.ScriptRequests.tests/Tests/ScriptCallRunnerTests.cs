using Backend.Models.ScriptRequests;
using Backend.Services.ScriptRequests;
using Backend.tests.Fixtures;
using Microsoft.Extensions.Logging;
using Pooshit.Http;
using static Backend.tests.Fixtures.ApiAccesses;

namespace Backend.tests.Tests;

/// <summary>What the calls of a released change do at the other end.</summary>
[TestFixture, Parallelizable]
public sealed class ScriptCallRunnerTests {
    static Task<ScriptOutcome> RunAsync(ApiStandIn api, ScriptStepParameters[] steps, CallLimits? limits = null,
        Func<string, Task<bool>>? save = null, CancellationToken ct = default, ScriptAccess? access = null, LogCapture? logs = null) {
        access ??= For(api);
        ScriptCallRunner runner = new(new HttpService(new CancellableCallHandler { InnerHandler = api.Handler() }) {
            Timeout = Timeout.InfiniteTimeSpan
        }, limits ?? new CallLimits(), new Logger<ScriptCallRunner>(new LoggerFactory([logs ?? new LogCapture()])));
        return runner.RunAsync(1, new(access, ScriptStepCheck.Freeze(steps, access)), save ?? (_ => Task.FromResult(true)), ct);
    }

    static ApiAnswer? OnWrites(ApiRequest request, ApiAnswer answer) => request.Method != "GET" && request.Target != "/token" ? answer : null;

    [Test, Parallelizable, Category("Unit")]
    public void RunAsync_CallWithoutBodyIsSentOnce_ServerCountsOne(
        [Values("POST", "DELETE")] string method, [Values] bool tls, [Values] bool newConnection) {
        using ApiStandIn api = new(tls, newConnection);
        api.Behaviour = request => OnWrites(request, new(Drop: true));

        ScriptOutcome outcome = RunAsync(api, [Call(method, "/v1/items/1")]).GetAwaiter().GetResult();

        Assert.That(api.Writes, Has.Length.EqualTo(1));
        Assert.That(api.Writes[0].Method, Is.EqualTo(method));
        Assert.That(api.Writes[0].Headers, Does.Contain("Content-Length: 0"));
        Assert.That(api.Writes[0].Connection == api.Requests.First().Connection, Is.EqualTo(!newConnection));
        Assert.That(outcome.Interrupted, Is.True);
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RunAsync_CallWithoutAnswerIsUnknown_AndNotRepeated() {
        using ApiStandIn api = new();
        api.Behaviour = request => OnWrites(request, new(Drop: true));

        ScriptOutcome outcome = await RunAsync(api, [Call("POST", "/v1/items", "{}"), Call("POST", "/v1/items/2", "{}")]);

        Assert.That(api.Writes, Has.Length.EqualTo(1));
        Assert.That(outcome.Interrupted, Is.True);
        Assert.That(outcome.Output, Is.EqualTo("step 1: no answer, it may have been done\nstep 2: not sent"));
    }

    [TestCase(408), Parallelizable, Category("Unit")]
    [TestCase(500)]
    [TestCase(502)]
    [TestCase(503)]
    [TestCase(504)]
    [TestCase(307)]
    public async Task RunAsync_GatewayErrorIsUnknown_AndStopsTheRest(int status) {
        using ApiStandIn api = new();
        api.Behaviour = request => request.Target == "/v1/items/1" ? new(status) : null;

        ScriptOutcome outcome = await RunAsync(api, [Call("POST", "/v1/items/1"), Call("POST", "/v1/items/2")]);

        Assert.That(outcome.Interrupted, Is.True);
        Assert.That(outcome.Accepted, Is.False);
        Assert.That(outcome.Output, Is.EqualTo($"step 1: answered {status} and may have been done\nstep 2: not sent"));
        Assert.That(api.Writes, Has.Length.EqualTo(1));
    }

    [TestCase(400), Parallelizable, Category("Unit")]
    [TestCase(401)]
    [TestCase(409)]
    [TestCase(499)]
    public async Task RunAsync_StopsAtTheFirstAnswerThatIsNoSuccess_AsFailedForARefusal(int status) {
        using ApiStandIn api = new();
        api.Behaviour = request => request.Target == "/v1/items/3" ? new(status) : null;

        ScriptOutcome outcome = await RunAsync(api, Enumerable.Range(1, 5).Select(i => Call("POST", $"/v1/items/{i}")).ToArray());

        Assert.That(outcome.Interrupted, Is.False);
        Assert.That(outcome.Accepted, Is.False);
        Assert.That(outcome.Output, Is.EqualTo(
            $"step 1: accepted with 200\nstep 2: accepted with 200\nstep 3: refused with {status}\nsteps 4 to 5: not sent"));
        Assert.That(api.Writes.Select(write => write.Target), Is.EqualTo(new[] { "/v1/items/1", "/v1/items/2", "/v1/items/3" }));
        Assert.That(api.Requests.Count(request => request.Target == "/token"), Is.EqualTo(1));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RunAsync_AllAccepted_SucceedsWithOneLogin() {
        using ApiStandIn api = new();

        ScriptOutcome outcome = await RunAsync(api, [Call("POST", "/v1/items/1?a=1&b=[2]", "{\"x\":1}")]);

        Assert.That(outcome.Accepted, Is.True);
        Assert.That(outcome.Output, Is.EqualTo("step 1: accepted with 200"));
        ApiRequest login = api.Requests.First();
        Assert.That(login.Target, Is.EqualTo("/token"));
        Assert.That(login.Body, Is.EqualTo("grant_type=password&client_id=client&client_secret=client-secret-value&username=operator&password=password-value"));
        ApiRequest write = api.Writes.Single();
        Assert.That(write.Target, Is.EqualTo("/v1/items/1?a=1&b=[2]"));
        Assert.That(write.Headers, Does.Contain($"Authorization: Bearer {ApiStandIn.AccessToken}"));
        Assert.That(write.Headers, Does.Contain("Accept: application/json"));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RunAsync_AccessWithoutUser_AsksForTheClientAlone() {
        using ApiStandIn api = new();
        ScriptAccess access = For(api);
        access.User = null;

        await RunAsync(api, [Call("POST", "/v1/items")], access: access);

        Assert.That(api.Requests.First().Body, Is.EqualTo("grant_type=client_credentials&client_id=client&client_secret=client-secret-value"));
    }

    [TestCase(401, "{}"), Parallelizable, Category("Unit")]
    [TestCase(200, "{\"other\":1}")]
    [TestCase(200, "not json")]
    public async Task RunAsync_LoginWithoutToken_SendsNothing(int status, string body) {
        using ApiStandIn api = new();
        api.Behaviour = request => request.Target == "/token" ? new(status, body) : null;

        ScriptOutcome outcome = await RunAsync(api, [Call("POST", "/v1/items")]);

        Assert.That(api.Requests, Has.Count.EqualTo(1));
        Assert.That(outcome.Output, Is.EqualTo("no login; nothing sent"));
        Assert.That(outcome.Interrupted, Is.False);
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RunAsync_SentBodyIsTheShownBody_ByteForByte() {
        using ApiStandIn api = new();
        ScriptStepParameters step = Call("PATCH", "/v1/items/1", "{ \"a\": 5.0, \"name\": \"G\\u00fcte\\n<&>\" }");
        string shown = ScriptStepCheck.Freeze([step], For(api)).Single().Body;

        await RunAsync(api, [step]);

        Assert.That(api.Writes.Single().Body, Is.EqualTo(shown).And.EqualTo("{\"a\":5.0,\"name\":\"G\u00fcte\\n<&>\"}"));
        Assert.That(api.Writes.Single().Headers, Does.Contain("Content-Type: application/json; charset=utf-8"));
    }

    [TestCase("empty", null, "{\"a\":null}", true), Parallelizable, Category("Unit")]
    [TestCase("empty", null, "{}", false)]
    [TestCase("empty", null, "{\"a\":\"\"}", false)]
    [TestCase("empty", null, "{\"A\":null}", false)]
    [TestCase("missing", null, "{}", true)]
    [TestCase("missing", null, "{\"a\":null}", false)]
    [TestCase("missing", null, "{\"A\":1}", false)]
    [TestCase("value", "1", "{}", false)]
    [TestCase("value", "1", "{\"a\":1.00}", true)]
    [TestCase("value", "1", "{\"a\":\"1\"}", false)]
    [TestCase("value", "12345678901234567890123", "{\"a\":12345678901234567890124}", false)]
    [TestCase("value", "{\"x\":1,\"y\":[2]}", "{\"a\":{\"y\":[2],\"x\":1}}", true)]
    public async Task RunAsync_MissingFieldIsNotTheSameAsEmpty_AndValuesAreCompared(string expect, string? value, string record, bool fits) {
        using ApiStandIn api = new();
        api.Records["/v1/items/1"] = record;

        ScriptOutcome outcome = await RunAsync(api, [Call("POST", "/v1/items", null, When("/v1/items/1", expect, value, "a"))]);

        Assert.That(outcome.Accepted, Is.EqualTo(fits), outcome.Output);
        Assert.That(api.Writes, Has.Length.EqualTo(fits ? 1 : 0));
    }

    [TestCase("{\"list\":[]}", true), Parallelizable, Category("Unit")]
    [TestCase("{}", false)]
    [TestCase("{\"list\":null}", false)]
    [TestCase("{\"list\":{}}", false)]
    [TestCase("{\"list\":[1]}", false)]
    public async Task RunAsync_MissingListIsNotZeroEntries_Always(string record, bool fits) {
        using ApiStandIn api = new();
        api.Records["/v1/items"] = record;

        ScriptOutcome outcome = await RunAsync(api, [Call("POST", "/v1/items/1", null, When("/v1/items", "count", "0", "list"))]);

        Assert.That(outcome.Accepted, Is.EqualTo(fits), outcome.Output);
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RunAsync_CountOfTheWholeAnswer_Fits() {
        using ApiStandIn api = new();
        api.Records["/v1/items"] = "[{},{}]";

        ScriptOutcome outcome = await RunAsync(api, [Call("POST", "/v1/items/1", null, When("/v1/items", "count", "2"))]);

        Assert.That(outcome.Accepted, Is.True, outcome.Output);
    }

    [TestCase(400), Parallelizable, Category("Unit")]
    [TestCase(404)]
    [TestCase(500)]
    public async Task RunAsync_ConditionAnsweredWithAnErrorFails_EvenForMissing(int status) {
        using ApiStandIn api = new();
        api.Behaviour = request => request.Method == "GET" ? new(status, "{}") : null;

        ScriptOutcome outcome = await RunAsync(api, [Call("POST", "/v1/items", null, When("/v1/items/1", "missing", null, "a"))]);

        Assert.That(api.Requests.Any(request => request.Method == "GET"), Is.True);
        Assert.That(api.Writes, Is.Empty);
        Assert.That(outcome.Interrupted, Is.False);
        Assert.That(outcome.Output, Does.StartWith("step 1: the condition does not fit").And.EndWith("nothing sent"));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RunAsync_FailedConditionBeforeTheRunSendsNothing_EvenForALaterStep() {
        using ApiStandIn api = new();
        api.Records["/v1/items/9"] = "{\"a\":2}";

        ScriptOutcome outcome = await RunAsync(api, [
            Call("POST", "/v1/items/1"), Call("POST", "/v1/items/2", null, When("/v1/items/9", "value", "1", "a"))
        ]);

        Assert.That(api.Writes, Is.Empty);
        Assert.That(outcome.Output, Does.StartWith("step 2: the condition does not fit"));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RunAsync_FailedConditionInTheMiddleStopsTheRest_AfterRepeatingIt() {
        using ApiStandIn api = new();
        api.Records["/v1/items/9"] = "{\"a\":1}";
        api.Behaviour = request => {
            if (request.Target == "/v1/items/1")
                api.Records["/v1/items/9"] = "{\"a\":2}";
            return null;
        };

        ScriptOutcome outcome = await RunAsync(api, [
            Call("POST", "/v1/items/1"), Call("POST", "/v1/items/2", null, When("/v1/items/9", "value", "1", "a")), Call("POST", "/v1/items/3")
        ]);

        Assert.That(api.Writes.Select(write => write.Target), Is.EqualTo(new[] { "/v1/items/1" }));
        Assert.That(outcome.Interrupted, Is.False);
        Assert.That(outcome.Output, Is.EqualTo(
            "step 1: accepted with 200\nstep 2: the condition does not fit or could not be read\nstep 3: not sent"));
    }

    [TestCase("100", "100.0", true), Parallelizable, Category("Unit")]
    [TestCase("100.00", "100", true)]
    [TestCase("100.5", "100", false)]
    [Description("A wallet budget read is the old value of its JSON Patch, with and without decimals.")]
    public async Task RunAsync_WalletBudgetCondition_IsOldValueAndCompared(string expected, string stored, bool fits) {
        using ApiStandIn api = new();
        api.Records["/v1/accounts/5"] = $"{{\"monthlyBudget\":{stored},\"amount\":7}}";
        ScriptStepParameters step = Call("PATCH", "/v1/accounts/5", "[{\"op\":\"replace\",\"path\":\"/monthlybudget\",\"value\":250.00}]",
            When("/v1/accounts/5", "value", expected, "monthlyBudget"));

        ScriptOutcome outcome = await RunAsync(api, [step]);

        Assert.That(ScriptStepCheck.Freeze([step], For(api)).Single().Conditions.Single().OldValue, Is.True);
        Assert.That(outcome.Accepted, Is.EqualTo(fits), outcome.Output);
        Assert.That(api.Writes.Select(write => write.Body), Is.EqualTo(fits
            ? new[] { "[{\"op\":\"replace\",\"path\":\"/monthlybudget\",\"value\":250.00}]" }
            : []));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RunAsync_ProgressIsSavedBeforeEachCall_WithWhatHappenedSoFar() {
        using ApiStandIn api = new();
        List<(string Progress, int Sent)> saved = [];

        await RunAsync(api, [Call("POST", "/v1/items/1"), Call("POST", "/v1/items/2")], save: progress => {
            saved.Add((progress, api.Writes.Length));
            return Task.FromResult(true);
        });

        Assert.That(saved, Is.EqualTo(new[] {
            ("step 1: is being sent", 0),
            ("step 1: accepted with 200\nstep 2: is being sent", 1)
        }));
    }

    [TestCase(false), Parallelizable, Category("Unit")]
    [TestCase(true)]
    public async Task RunAsync_NoteNotSavedMeansNotSent_AlsoWhenSavingThrows(bool throws) {
        using ApiStandIn api = new();
        int saves = 0;

        ScriptOutcome outcome = await RunAsync(api, [Call("POST", "/v1/items/1"), Call("POST", "/v1/items/2"), Call("POST", "/v1/items/3")],
            save: _ => ++saves == 1 ? Task.FromResult(true)
                : throws ? throw new IOException("no database") : Task.FromResult(false));

        Assert.That(api.Writes.Select(write => write.Target), Is.EqualTo(new[] { "/v1/items/1" }));
        Assert.That(outcome.Output, Is.EqualTo(
            "step 1: accepted with 200\nstep 2: not sent, the progress could not be saved\nstep 3: not sent"));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RunAsync_TimeLimitCancelsTheCallItself_AfterTheCallBudget() {
        using ApiStandIn api = new();
        api.Behaviour = request => OnWrites(request, new(Hang: true));

        Task<ScriptOutcome> run = RunAsync(api, [Call("POST", "/v1/items")], new CallLimits { Call = TimeSpan.FromSeconds(1) });

        Assert.That(await Task.WhenAny(run, Task.Delay(10000)), Is.SameAs(run));
        ScriptOutcome outcome = await run;
        Assert.That(api.Writes, Has.Length.EqualTo(1));
        Assert.That(outcome.Interrupted, Is.True);
        Assert.That(await Task.WhenAny(api.Abandoned.Task, Task.Delay(10000)), Is.SameAs(api.Abandoned.Task));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RunAsync_RunBudgetSpent_CancelsTheCallAndSendsNoFurtherOne() {
        using ApiStandIn api = new();
        api.Behaviour = request => OnWrites(request, new(Hang: true));

        Task<ScriptOutcome> run = RunAsync(api, [Call("POST", "/v1/items/1"), Call("POST", "/v1/items/2")],
            new CallLimits { Run = TimeSpan.FromSeconds(2) });

        Assert.That(await Task.WhenAny(run, Task.Delay(10000)), Is.SameAs(run));
        ScriptOutcome outcome = await run;

        Assert.That(outcome.Output, Is.EqualTo("step 1: no answer, it may have been done\nstep 2: not sent"));
        Assert.That(api.Writes, Has.Length.EqualTo(1));
    }

    [TestCase(1, "the run ran out of time or DiVoid stopped\nsteps 1 to 50: not sent"), Parallelizable, Category("Unit")]
    [TestCase(81, "step 30: accepted with 200\nthe run ran out of time or DiVoid stopped\nsteps 31 to 50: not sent")]
    public async Task RunAsync_RunEndedWhileReadingOfTheMostSteps_SaysWhatWasNotSent(int endingRead, string end) {
        using ApiStandIn api = new();
        using CancellationTokenSource run = new();
        int reads = 0;
        api.Behaviour = request => {
            if (request.Method != "GET" || Interlocked.Increment(ref reads) != endingRead)
                return null;
            run.Cancel();
            return new(Hang: true);
        };
        api.Records["/v1/items/1"] = "{\"a\":1}";
        ScriptStepParameters step = Call("POST", "/v1/items", "{}", When("/v1/items/1", "value", "1", "a"));

        ScriptOutcome outcome = await RunAsync(api, Enumerable.Repeat(step, 50).ToArray(), ct: run.Token);

        Assert.That(reads, Is.EqualTo(endingRead));
        Assert.That(outcome.Output, Does.EndWith(end));
        Assert.That(outcome.Interrupted, Is.False);
        Assert.That(api.Writes, Has.Length.EqualTo(endingRead == 1 ? 0 : 30));
    }

    const string Ended = "the run ran out of time or DiVoid stopped";

    static CallLimits EndingByTime(bool byTime) => byTime ? new() { Run = TimeSpan.FromSeconds(2) } : new();

    [TestCase(1, false, Ended + "\nsteps 1 to 3: not sent"), Parallelizable, Category("Unit")]
    [TestCase(1, true, Ended + "\nsteps 1 to 3: not sent")]
    [TestCase(4, false, Ended + "\nsteps 1 to 3: not sent")]
    [TestCase(4, true, Ended + "\nsteps 1 to 3: not sent")]
    [TestCase(7, false, "step 1: accepted with 200\n" + Ended + "\nsteps 2 to 3: not sent")]
    [TestCase(7, true, "step 1: accepted with 200\n" + Ended + "\nsteps 2 to 3: not sent")]
    public async Task RunAsync_RunEndedDuringTheLoginOrARead_NamesEveryStep(int endingRequest, bool byTime, string report) {
        using ApiStandIn api = new();
        using CancellationTokenSource run = new();
        int requests = 0;
        api.Behaviour = _ => {
            if (Interlocked.Increment(ref requests) != endingRequest)
                return null;
            if (!byTime)
                run.Cancel();
            return new(Hang: true);
        };
        api.Records["/v1/items/1"] = "{\"a\":1}";
        ScriptStepParameters step = Call("POST", "/v1/items", "{}", When("/v1/items/1", "value", "1", "a"));

        ScriptOutcome outcome = await RunAsync(api, [step, step, step], EndingByTime(byTime), ct: run.Token);

        Assert.That(requests, Is.EqualTo(endingRequest));
        Assert.That(outcome.Output, Is.EqualTo(report));
        Assert.That(outcome.Interrupted, Is.False);
    }

    [TestCase(false), Parallelizable, Category("Unit")]
    [TestCase(true)]
    public async Task RunAsync_RunEndedWhileTheProgressIsSaved_DoesNotSendTheStepNorCallItUnknown(bool byTime) {
        using ApiStandIn api = new();
        using CancellationTokenSource run = new();
        CallLimits limits = EndingByTime(byTime);
        int saves = 0;

        ScriptOutcome outcome = await RunAsync(api,
            [Call("POST", "/v1/items/1"), Call("POST", "/v1/items/2"), Call("POST", "/v1/items/3")], limits, async _ => {
                if (++saves == 2) {
                    if (byTime)
                        await Task.Delay(limits.Run + TimeSpan.FromSeconds(1));
                    else
                        await run.CancelAsync();
                }

                return true;
            }, run.Token);

        Assert.That(saves, Is.EqualTo(2));
        Assert.That(outcome.Output, Is.EqualTo("step 1: accepted with 200\n" + Ended + "\nsteps 2 to 3: not sent"));
        Assert.That(outcome.Interrupted, Is.False);
        Assert.That(api.Writes.Select(write => write.Target), Is.EqualTo(new[] { "/v1/items/1" }));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RunAsync_HugeAnswerIsCut_AsAFailedCondition() {
        using ApiStandIn api = new();
        api.Records["/v1/items/1"] = $"{{\"a\":1,\"filler\":\"{new string('x', 5000)}\"}}";
        ScriptStepParameters[] steps = [Call("POST", "/v1/items", null, When("/v1/items/1", "value", "1", "a"))];

        ScriptOutcome whole = await RunAsync(api, steps);
        ScriptOutcome cut = await RunAsync(api, steps, new CallLimits { AnswerBytes = 4000 });

        Assert.That(whole.Accepted, Is.True);
        Assert.That(cut.Output, Does.Contain("nothing sent"));
        Assert.That(api.Writes, Has.Length.EqualTo(1));
    }

    [TestCase("{\"a\":[]}", "missing", null), Parallelizable, Category("Unit")]
    [TestCase("{\"a\":[{\"c\":1}]}", "missing", null)]
    [TestCase("{\"a\":[{\"b\":1}]}", "value", "1")]
    [TestCase("{\"a\":[{\"b\":null}]}", "empty", null)]
    [TestCase("{\"a\":[{\"b\":[]}]}", "count", "0")]
    [TestCase("{\"a\":1}", "missing", null)]
    [TestCase("{\"a\":\"b\"}", "missing", null)]
    public async Task RunAsync_ConditionThroughAListOrAValue_NeverFits(string record, string expect, string? value) {
        using ApiStandIn api = new();
        api.Records["/v1/items/1"] = record;

        ScriptOutcome outcome = await RunAsync(api, [Call("POST", "/v1/items", null, When("/v1/items/1", expect, value, "a", "b"))]);

        Assert.That(api.Requests.Any(request => request.Method == "GET"), Is.True);
        Assert.That(api.Writes, Is.Empty);
        Assert.That(outcome.Output, Does.Contain("nothing sent"));
    }

    static readonly string[] Unreadable = [
        "{\"a\":\"\\ud800\"}", "{\"a\":1,\"x\":[\"\\udc00\"]}", "{\"a\":1,\"\\ud800\":2}", "{\"a\":1,\"x\":{\"y\":1,\"y\":2}}"
    ];

    [Test, Parallelizable, Category("Unit")]
    public async Task RunAsync_UnreadableTextBeforeTheRun_SendsNothing([ValueSource(nameof(Unreadable))] string record) {
        using ApiStandIn api = new();
        api.Records["/v1/specs/11"] = record;

        ScriptOutcome call = await RunAsync(api, [Call("POST", "/v1/items", null, When("/v1/specs/11", "value", "1", "a"))]);
        ScriptOutcome change = await RunAsync(api, [Change("/v1/specs/11", "1", "2", "a")]);

        Assert.That(api.Writes, Is.Empty);
        Assert.That(call.Output, Does.Contain("nothing sent"));
        Assert.That(change.Output, Does.Contain("nothing sent"));
        Assert.That(call.Interrupted || change.Interrupted, Is.False);
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RunAsync_UnreadableTextDuringTheRun_KeepsTheProgress([ValueSource(nameof(Unreadable))] string record) {
        using ApiStandIn api = new();
        api.Records["/v1/specs/11"] = "{\"a\":1}";
        api.Behaviour = request => {
            if (request.Target == "/v1/items/1")
                api.Records["/v1/specs/11"] = record;
            return null;
        };

        ScriptOutcome outcome = await RunAsync(api, [
            Call("POST", "/v1/items/1"), Call("POST", "/v1/items/2", null, When("/v1/specs/11", "value", "1", "a"))
        ]);

        Assert.That(outcome.Output, Is.EqualTo("step 1: accepted with 200\nstep 2: the condition does not fit or could not be read"));
        Assert.That(api.Writes, Has.Length.EqualTo(1));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RunAsync_UnreadableTextAfterTheChange_IsNotConfirmed([ValueSource(nameof(Unreadable))] string record) {
        using ApiStandIn api = new();
        api.Records["/v1/specs/11"] = "{\"a\":1}";
        api.Behaviour = request => {
            if (request.Method != "PUT")
                return null;
            api.Records["/v1/specs/11"] = record;
            return new();
        };

        ScriptOutcome outcome = await RunAsync(api, [Change("/v1/specs/11", "1", "2", "a")]);

        Assert.That(outcome.Output, Is.EqualTo("step 1: accepted with 200, but not confirmed"));
        Assert.That(outcome.Interrupted, Is.True);
    }

    static string Logged(LogCapture logs) => string.Join('\n', logs.Messages);

    [Test, Parallelizable, Category("Unit")]
    public async Task RunAsync_FailedLogin_LogsItsCause() {
        LogCapture refused = new();
        LogCapture untrusted = new();
        using ApiStandIn api = new();
        using ApiStandIn other = new();
        ScriptAccess unreachable = For(api);
        unreachable.TokenAddress = "https://localhost:1/token";
        ScriptAccess untrustworthy = For(api);
        untrustworthy.TokenAddress = other.TokenAddress;

        await RunAsync(api, [Call("POST", "/v1/items")], access: unreachable, logs: refused);
        await RunAsync(api, [Call("POST", "/v1/items")], access: untrustworthy, logs: untrusted);

        Assert.That(Logged(refused), Does.Contain("login.failed").And.Contain("Connection refused"));
        Assert.That(Logged(untrusted), Does.Contain("login.failed").And.Contain("AuthenticationException"));
        Assert.That(Logged(refused) + Logged(untrusted), Does.Not.Contain("password-value").And.Not.Contain("client-secret-value"));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RunAsync_FailedReadAndCall_LogTheirCause() {
        LogCapture read = new();
        LogCapture call = new();
        using ApiStandIn api = new();
        api.Behaviour = request => request.Method == "GET" || request.Target == "/v1/items" ? new(Drop: true) : null;

        await RunAsync(api, [Call("POST", "/v1/items", null, When("/v1/items/1", "empty", null, "a"))], logs: read);
        await RunAsync(api, [Call("POST", "/v1/items")], logs: call);

        Assert.That(read.Entries.Single(entry => entry.Exception != null).Exception, Is.InstanceOf<HttpRequestException>());
        Assert.That(call.Entries.Single(entry => entry.Exception != null).Exception, Is.InstanceOf<HttpRequestException>());
        Assert.That(Logged(read) + Logged(call), Does.Not.Contain(ApiStandIn.AccessToken));
    }

    [TestCase(404, "{}"), Parallelizable, Category("Unit")]
    [TestCase(200, "{\"a\":\"0123456789012345678901234567890123456789012345678901234567890123456789\"}")]
    public async Task RunAsync_ReadRefused_LogsItsStatus(int status, string body) {
        LogCapture logs = new();
        using ApiStandIn api = new();
        api.Behaviour = request => request.Method == "GET" ? new(status, body) : null;

        await RunAsync(api, [Call("POST", "/v1/items", null, When("/v1/items/1", "empty", null, "a"))],
            new CallLimits { AnswerBytes = 64 }, logs: logs);

        Assert.That(Logged(logs), Does.Contain($"read.refused id=1 status={status}"));
    }

    [TestCase("{\"secret-content\":1,\"secret-content\":2}"), Parallelizable, Category("Unit")]
    [TestCase("{\"access_token\":\"secret-content")]
    [TestCase("secret-content")]
    public async Task RunAsync_UnreadableAnswer_LogsItsKindWithoutItsContent(string answer) {
        LogCapture logs = new();
        using ApiStandIn api = new();
        api.Behaviour = request => request.Target == "/token" ? new(Body: answer) : null;

        await RunAsync(api, [Call("POST", "/v1/items")], logs: logs);

        Assert.That(Logged(logs), Does.Contain("login.failed").And.Contain("Exception").And.Contain(" at "));
        Assert.That(Logged(logs), Does.Not.Contain("secret-content"));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RunAsync_MalformedAnswer_DoesNotReachTheLog(
        [Values("/token", "/v1/items/1", "/v1/items")] string target,
        [Values("HTTP/1.1 secret-content\r\n\r\n", "HTTP/1.1 200 OK\r\nsecret-content\r\n\r\n",
            "HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\n\r\nsecret-content\r\n",
            "HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\n\r\n1\r\nasecret-content\r\n")] string answer) {
        LogCapture logs = new();
        using ApiStandIn api = new();
        api.Behaviour = request => request.Target == target ? new(Raw: answer) : null;
        api.Records["/v1/items/1"] = "{}";

        await RunAsync(api, [Call("POST", "/v1/items", null, When("/v1/items/1", "missing", null, "a"))], logs: logs);

        Assert.That(api.Requests.Any(request => request.Target == target), Is.True);
        Assert.That(Logged(logs), Does.Not.Contain("secret-content").And.Not.Contain("73-65-63-72-65-74"));
    }

    const string Huge = "{\"a\":77777e99999999999}";

    [Test, Parallelizable, Category("Unit")]
    public async Task RunAsync_NumberNoComparisonCanTake_KeepsTheProgress() {
        using ApiStandIn api = new();
        api.Records["/v1/specs/11"] = "{\"a\":1}";
        api.Behaviour = request => {
            if (request.Target == "/v1/items/1")
                api.Records["/v1/specs/11"] = Huge;
            return null;
        };

        ScriptOutcome outcome = await RunAsync(api, [
            Call("POST", "/v1/items/1"), Call("POST", "/v1/items/2", null, When("/v1/specs/11", "value", "1", "a"))
        ]);

        Assert.That(outcome.Output, Is.EqualTo("step 1: accepted with 200\nstep 2: the condition does not fit or could not be read"));
        Assert.That(api.Writes, Has.Length.EqualTo(1));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RunAsync_NumberNoComparisonCanTakeInTheRecord_SendsNoChange() {
        using ApiStandIn api = new();
        api.Records["/v1/specs/11"] = Huge;

        ScriptOutcome outcome = await RunAsync(api, [Change("/v1/specs/11", "1", "2", "a")]);

        Assert.That(api.Writes, Is.Empty);
        Assert.That(outcome.Output, Does.Contain("nothing sent"));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RunAsync_NumberNoComparisonCanTakeAfterTheChange_IsNotConfirmed() {
        using ApiStandIn api = new();
        api.Records["/v1/specs/11"] = "{\"a\":1}";
        api.Behaviour = request => {
            if (request.Method != "PUT")
                return null;
            api.Records["/v1/specs/11"] = Huge;
            return new();
        };

        ScriptOutcome outcome = await RunAsync(api, [Change("/v1/specs/11", "1", "2", "a")]);

        Assert.That(outcome.Output, Is.EqualTo("step 1: accepted with 200, but not confirmed"));
        Assert.That(outcome.Interrupted, Is.True);
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RunAsync_ChangeOneFieldSendsTheRestAsRead_AndSucceeds() {
        using ApiStandIn api = new();
        api.Records["/v1/specs/11"] = "{\"name\":\"a\",\"job\":{\"salary\":{\"from\":1},\"title\":\"G\\u00fcte\"},\"list\":[],\"none\":null}";

        ScriptOutcome outcome = await RunAsync(api, [Change("/v1/specs/11", "{\"from\":1}", "615", "job", "salary")]);

        Assert.That(outcome.Accepted, Is.True, outcome.Output);
        Assert.That(api.Writes.Single().Method, Is.EqualTo("PUT"));
        Assert.That(api.Writes.Single().Body, Is.EqualTo("{\"name\":\"a\",\"job\":{\"salary\":615,\"title\":\"G\u00fcte\"},\"list\":[],\"none\":null}"));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RunAsync_ChangeOfAMissingField_SetsIt() {
        using ApiStandIn api = new();
        api.Records["/v1/specs/11"] = "{\"job\":{}}";

        ScriptOutcome outcome = await RunAsync(api, [Change("/v1/specs/11", null, "1", "job", "salary")]);

        Assert.That(outcome.Accepted, Is.True, outcome.Output);
        Assert.That(api.Records["/v1/specs/11"], Is.EqualTo("{\"job\":{\"salary\":1}}"));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RunAsync_NumbersOfTheRestKeepTheirForm_Exactly() {
        using ApiStandIn api = new();
        const string numbers = "\"whole\":5.0,\"price\":0.10,\"exact\":0.1234567890123456789,\"big\":123456789012345678901234567890";
        api.Records["/v1/specs/11"] = $"{{\"a\":1,{numbers}}}";

        ScriptOutcome outcome = await RunAsync(api, [Change("/v1/specs/11", "1", "2", "a")]);

        Assert.That(outcome.Accepted, Is.True, outcome.Output);
        Assert.That(api.Writes.Single().Body, Is.EqualTo($"{{\"a\":2,{numbers}}}"));
    }

    [TestCase("{\"a\":{\"b\":3}}", "1", "a", "b"), Parallelizable, Category("Unit")]
    [TestCase("{\"a\":{\"b\":1}}", null, "a", "b")]
    [TestCase("{\"a\":{}}", "1", "a", "b")]
    [TestCase("{}", null, "a", "b")]
    [TestCase("{\"a\":null}", null, "a", "b")]
    [TestCase("{\"a\":{\"B\":1}}", null, "a", "b")]
    public async Task RunAsync_ChangeOneFieldWithOtherOldValueSendsNothing_NorWithoutItsParents(string record, string? old, string first,
        string second) {
        using ApiStandIn api = new();
        api.Records["/v1/specs/11"] = record;

        ScriptOutcome outcome = await RunAsync(api, [Change("/v1/specs/11", old, "2", first, second)]);

        Assert.That(api.Requests.Any(request => request.Method == "GET"), Is.True);
        Assert.That(api.Writes, Is.Empty);
        Assert.That(outcome.Output, Does.Contain("nothing sent"));
    }

    [TestCase("{\"list\":[{\"b\":1}]}", "0"), Parallelizable, Category("Unit")]
    [TestCase("{\"list\":[]}", "0")]
    public async Task RunAsync_FieldThroughAListIsRefused_BeforeAnythingIsSent(string record, string position) {
        using ApiStandIn api = new();
        api.Records["/v1/specs/11"] = record;

        ScriptOutcome asValue = await RunAsync(api, [Change("/v1/specs/11", "1", "2", "list", position, "b")]);
        ScriptOutcome asMissing = await RunAsync(api, [Change("/v1/specs/11", null, "2", "list", "b")]);

        Assert.That(api.Writes, Is.Empty);
        Assert.That(asValue.Output, Does.Contain("nothing sent"));
        Assert.That(asMissing.Output, Does.Contain("nothing sent"));
    }

    [TestCase("{\"a\":2,\"b\":0.10}", true), Parallelizable, Category("Unit")]
    [TestCase("{\"b\":0.10,\"a\":2.0}", true)]
    [TestCase("{\"a\":2,\"b\":0.1}", false)]
    [TestCase("{\"a\":1,\"b\":0.10}", false)]
    [TestCase("{\"a\":2,\"b\":0.10,\"c\":1}", false)]
    [TestCase("{\"a\":2}", false)]
    [TestCase("{\"b\":0.10}", false)]
    public async Task RunAsync_RecordAfterTheChange_MustDifferOnlyInTheField(string after, bool expected) {
        using ApiStandIn api = new();
        api.Records["/v1/specs/11"] = "{\"a\":1,\"b\":0.10}";
        api.Behaviour = request => {
            if (request.Method != "PUT")
                return null;
            api.Records["/v1/specs/11"] = after;
            return new();
        };

        ScriptOutcome outcome = await RunAsync(api, [Change("/v1/specs/11", "1", "2", "a")]);

        Assert.That(api.Writes, Has.Length.EqualTo(1));
        Assert.That(outcome.Interrupted, Is.False);
        Assert.That(outcome.Accepted, Is.EqualTo(expected), outcome.Output);
        Assert.That(outcome.Output, Does.Contain(expected ? "step 1: accepted with 200" : "but the record is not as expected"));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RunAsync_ReadAfterTheChangeFails_IsUnknown() {
        using ApiStandIn api = new();
        api.Records["/v1/specs/11"] = "{\"a\":1}";
        api.Behaviour = request => request.Method == "GET" && api.Writes.Length > 0 ? new(500) : null;

        ScriptOutcome outcome = await RunAsync(api, [Change("/v1/specs/11", "1", "2", "a")]);

        Assert.That(outcome.Interrupted, Is.True);
        Assert.That(outcome.Output, Is.EqualTo("step 1: accepted with 200, but not confirmed"));
    }
}
