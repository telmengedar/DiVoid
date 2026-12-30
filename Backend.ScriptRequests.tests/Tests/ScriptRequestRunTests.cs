using System.Net;
using Backend.Models.Messages;
using Backend.Models.ScriptRequests;
using Backend.Services.ScriptRequests;
using Backend.tests.Fixtures;
using Microsoft.Extensions.DependencyInjection;
using Pooshit.Json;

namespace Backend.tests.Tests;

/// <summary>What a Yes does: at most one run, and every run ends in a known state with a message.</summary>
[TestFixture, Parallelizable]
public sealed class ScriptRequestRunTests {
    static async Task<(ScriptRequestDetails Request, string Token)> WaitingAsync(ScriptRequestFixture fixture) =>
        (await fixture.RequestAsync(), fixture.Token(fixture.ReleaserId));

    static async Task MakeRunningSinceAsync(ScriptRequestFixture fixture, long id, TimeSpan age) {
        DateTime since = fixture.Clock.GetUtcNow().UtcDateTime - age;
        long releaser = fixture.ReleaserId;
        await fixture.Database.Update<ScriptRequest>()
            .Set(r => r.State == ScriptRequestState.Running, r => r.DecidedBy == releaser, r => r.DecidedAt == since)
            .Where(r => r.Id == id).ExecuteAsync();
    }

    [TestCase(false), Parallelizable, Category("Unit")]
    [TestCase(true)]
    public async Task ApproveAsync_ReleaserToken_RunsTheStoredScriptAndTellsTheResult(bool postgres) {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(postgres);
        ScriptRequestDetails request = await fixture.RequestAsync("[divoid]");
        ScriptRequestFixture.WriteScript(fixture.Scripts, "promote", ScriptRequestFixture.Declaration, "echo changed");

        (HttpStatusCode status, string body) = await fixture.ApproveAsync(request.Id, fixture.Token(fixture.ReleaserId));
        await fixture.WaitForRunsAsync(1);
        fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        fixture.Runner.End(new(0, "promoted\n"));
        ScriptRequest row = await fixture.WaitForAsync(request.Id, ScriptRequestState.Succeeded);

        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
        Assert.That(Json.Read<ScriptRequestDetails>(body).State, Is.EqualTo(ScriptRequestState.Running));
        ScriptRun run = fixture.Runner.Runs.Single();
        Assert.That(run.Text, Is.EqualTo(ScriptRequestFixture.Text));
        Assert.That(run.Arguments, Is.EqualTo(new[] { "owner/name", ScriptRequestFixture.Commit, "master" }));
        Assert.That(run.TimeLimit, Is.EqualTo(TimeSpan.FromMinutes(10)));
        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Succeeded));
        Assert.That(row.DecidedBy, Is.EqualTo(fixture.ReleaserId));
        Assert.That(row.ExitCode, Is.EqualTo(0));
        Assert.That(row.FinishedAt, Is.EqualTo(fixture.Clock.GetUtcNow().UtcDateTime));
        Assert.That(row.Output, Is.EqualTo("promoted\n"));
        Message message = (await fixture.MessagesAsync()).Single();
        Assert.That(message.RecipientId, Is.EqualTo(fixture.AgentId));
        Assert.That(message.Subject, Is.EqualTo($"[divoid] script request {request.Id}: succeeded"));
        Assert.That(message.Body, Does.Contain("State: succeeded").And.Contain("Exit code: 0").And.Contain("promoted"));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task FinishAsync_NonZeroExit_StoresFailed() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();
        (ScriptRequestDetails request, string token) = await WaitingAsync(fixture);
        Assert.That((await fixture.ApproveAsync(request.Id, token)).Status, Is.EqualTo(HttpStatusCode.OK));
        await fixture.WaitForRunsAsync(1);

        fixture.Runner.End(new(3, "rejected"));
        ScriptRequest row = await fixture.WaitForAsync(request.Id, ScriptRequestState.Failed);

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Failed));
        Assert.That((await fixture.MessagesAsync()).Single().Body, Does.Contain("Exit code: 3"));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task FinishAsync_LongOutput_SendsOnlyItsEnd() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();
        (ScriptRequestDetails request, string token) = await WaitingAsync(fixture);
        await fixture.ApproveAsync(request.Id, token);
        await fixture.WaitForRunsAsync(1);

        fixture.Runner.End(new(0, "FIRST" + new string('x', 5000) + "LAST"));
        await fixture.WaitForAsync(request.Id, ScriptRequestState.Succeeded);

        string body = (await fixture.MessagesAsync()).Single().Body;
        Assert.That(body, Does.EndWith("LAST").And.Not.Contain("FIRST"));
    }

    [TestCase(false), Parallelizable, Category("Unit")]
    [TestCase(true)]
    public async Task FinishAsync_CutInsideACharacter_StoresAndTellsTheEnd(bool postgres) {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(postgres);
        (ScriptRequestDetails request, string token) = await WaitingAsync(fixture);
        await fixture.ApproveAsync(request.Id, token);
        await fixture.WaitForRunsAsync(1);
        string output = string.Concat(Enumerable.Repeat("\U0001F600", 2500)) + "x";
        Assert.That(char.IsLowSurrogate(output[^4000]), Is.True);

        fixture.Runner.End(new(0, output));
        ScriptRequest row = await fixture.WaitForAsync(request.Id, ScriptRequestState.Succeeded);

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Succeeded));
        Assert.That(row.ExitCode, Is.EqualTo(0));
        Assert.That((await fixture.MessagesAsync()).Single().Body, Does.EndWith("\U0001F600x"));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task FinishAsync_EndedWithoutExitCode_StoresFailed() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();
        (ScriptRequestDetails request, string token) = await WaitingAsync(fixture);
        await fixture.ApproveAsync(request.Id, token);
        await fixture.WaitForRunsAsync(1);

        fixture.Runner.End(new(null, "[DiVoid ended the script: time limit]"));
        ScriptRequest row = await fixture.WaitForAsync(request.Id, ScriptRequestState.Failed);

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Failed));
        Assert.That((await fixture.MessagesAsync()).Single().Body, Does.Contain("State: failed").And.Not.Contain("Exit code"));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task Start_RunnerThrows_StoresUnknownAndTells() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();
        (ScriptRequestDetails request, string token) = await WaitingAsync(fixture);
        await fixture.ApproveAsync(request.Id, token);
        await fixture.WaitForRunsAsync(1);

        fixture.Runner.Fail();
        ScriptRequest row = await fixture.WaitForAsync(request.Id, ScriptRequestState.Unknown);

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Unknown));
        Assert.That((await fixture.MessagesAsync()).Single().Body, Does.Contain("Look at the target"));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task ApproveAsync_ParametersInAnotherOrder_PassesThemInTheDeclaredOrder() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();
        ScriptRequestDetails request = await fixture.Services.GetRequiredService<IScriptRequestService>().CreateAsync(fixture.AgentId,
            new() {
                Script = "promote", Reason = "release",
                Parameters = new() { ["target"] = "master", ["commit"] = ScriptRequestFixture.Commit, ["repository"] = "owner/name" }
            });
        Assert.That((await fixture.RowAsync(request.Id)).Parameters, Does.StartWith("{\"target\""));

        await fixture.ApproveAsync(request.Id, fixture.Token(fixture.ReleaserId));
        await fixture.WaitForRunsAsync(1);

        Assert.That(fixture.Runner.Runs.Single().Arguments, Is.EqualTo(new[] { "owner/name", ScriptRequestFixture.Commit, "master" }));
    }

    [TestCase("\"timeLimitSeconds\":3600,"), Parallelizable, Category("Unit")]
    [TestCase("\"timeLimitSeconds\":0,")]
    [TestCase("")]
    public async Task ApproveAsync_NoUsableTimeLimit_GivesTenMinutes(string declared) {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();
        ScriptRequestFixture.WriteScript(fixture.Scripts, "promote",
            ScriptRequestFixture.Declaration.Replace("\"timeLimitSeconds\":600,", declared));
        (ScriptRequestDetails request, string token) = await WaitingAsync(fixture);

        await fixture.ApproveAsync(request.Id, token);
        await fixture.WaitForRunsAsync(1);

        Assert.That(fixture.Runner.Runs.Single().TimeLimit, Is.EqualTo(TimeSpan.FromMinutes(10)));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task ApproveAsync_TheRunningRequestAgain_SaysItNoLongerWaits() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();
        (ScriptRequestDetails request, string token) = await WaitingAsync(fixture);
        await fixture.ApproveAsync(request.Id, token);
        await fixture.WaitForRunsAsync(1);

        (HttpStatusCode status, string body) = await fixture.ApproveAsync(request.Id, token);

        Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), body);
        Assert.That(body, Does.Contain("script_request_not_waiting"));
        Assert.That(fixture.Runner.Runs.Count, Is.EqualTo(1));
    }

    [TestCase("approval"), Parallelizable, Category("Unit")]
    [TestCase("refusal")]
    public async Task Controller_DecisionWithoutCredentials_IsUnauthorized(string decision) {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();
        ScriptRequestDetails request = await fixture.RequestAsync();

        (HttpStatusCode status, string body) = await fixture.SendAsync(HttpMethod.Post,
            ScriptRequestFixture.Url(request.Id.ToString(), decision), "", "{}");

        Assert.That(status, Is.EqualTo(HttpStatusCode.Unauthorized), body);
        Assert.That((await fixture.RowAsync(request.Id)).State, Is.EqualTo(ScriptRequestState.Waiting));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task TryReserve_AfterTheShutdownBegan_IsRefused() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();
        IScriptRunHost runs = fixture.Services.GetRequiredService<IScriptRunHost>();
        Assert.That(runs.TryReserve(), Is.True);
        runs.Release();

        await fixture.StopAsync();

        Assert.That(runs.TryReserve(), Is.False);
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task ExpireAsync_DeclaredShorterLimit_JudgesTheRunByIt() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();
        ScriptRequestFixture.WriteScript(fixture.Scripts, "promote",
            ScriptRequestFixture.Declaration.Replace("\"timeLimitSeconds\":600", "\"timeLimitSeconds\":90"));
        ScriptRequestDetails request = await fixture.RequestAsync();
        IScriptRequestService requests = fixture.Services.GetRequiredService<IScriptRequestService>();
        await MakeRunningSinceAsync(fixture, request.Id, TimeSpan.FromSeconds(149));
        await requests.ExpireAsync(default);
        Assert.That((await fixture.RowAsync(request.Id)).State, Is.EqualTo(ScriptRequestState.Running));
        await MakeRunningSinceAsync(fixture, request.Id, TimeSpan.FromSeconds(151));

        await requests.ExpireAsync(default);

        Assert.That((await fixture.RowAsync(request.Id)).State, Is.EqualTo(ScriptRequestState.Unknown));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task ApproveAsync_DeclaredTimeLimit_IsGivenToTheRun() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();
        ScriptRequestFixture.WriteScript(fixture.Scripts, "promote",
            ScriptRequestFixture.Declaration.Replace("\"timeLimitSeconds\":600", "\"timeLimitSeconds\":90"));
        (ScriptRequestDetails request, string token) = await WaitingAsync(fixture);

        await fixture.ApproveAsync(request.Id, token);
        await fixture.WaitForRunsAsync(1);

        Assert.That(fixture.Runner.Runs.Single().TimeLimit, Is.EqualTo(TimeSpan.FromSeconds(90)));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task ApproveAsync_AdminApiKeyOfTheReleaser_StartsNothing() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();
        ScriptRequestDetails request = await fixture.RequestAsync();
        string key = await fixture.AddKeyAsync(fixture.ReleaserId, "admin");

        (HttpStatusCode status, string body) = await fixture.ApproveAsync(request.Id, key);

        Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden), body);
        Assert.That(body, Does.Contain("browser login"));
        Assert.That((await fixture.RowAsync(request.Id)).State, Is.EqualTo(ScriptRequestState.Waiting));
        Assert.That(fixture.Runner.Runs, Is.Empty);
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task ApproveAsync_UnlistedUser_StartsNothing() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();
        ScriptRequestDetails request = await fixture.RequestAsync();

        (HttpStatusCode status, string body) = await fixture.ApproveAsync(request.Id, fixture.Token(fixture.AgentId));

        Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden), body);
        Assert.That(fixture.Runner.Runs, Is.Empty);
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task ApproveAsync_DueButStillStoredAsWaiting_StartsNothing() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(expiryWorker: false);
        (ScriptRequestDetails request, string token) = await WaitingAsync(fixture);
        await fixture.MakeDueAsync(request.Id);

        (HttpStatusCode status, string body) = await fixture.ApproveAsync(request.Id, token);

        Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), body);
        Assert.That(body, Does.Contain("script_request_not_waiting"));
        Assert.That(fixture.Runner.Runs, Is.Empty);
    }

    [TestCase(false), Parallelizable, Category("Unit")]
    [TestCase(true)]
    public async Task ApproveAsync_TwoSimultaneousYes_StartOneRun(bool postgres) {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(postgres);
        (ScriptRequestDetails request, string token) = await WaitingAsync(fixture);

        (HttpStatusCode Status, string Body)[] answers = await Task.WhenAll(
            Task.Run(() => fixture.ApproveAsync(request.Id, token)), Task.Run(() => fixture.ApproveAsync(request.Id, token)));
        await fixture.WaitForRunsAsync(1);

        Assert.That(answers.Select(answer => answer.Status), Is.EquivalentTo(new[] { HttpStatusCode.OK, HttpStatusCode.Conflict }));
        Assert.That(fixture.Runner.Runs.Count, Is.EqualTo(1));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task ApproveAsync_AfterTheRunEnded_StartsNoSecondRun() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();
        (ScriptRequestDetails request, string token) = await WaitingAsync(fixture);
        await fixture.ApproveAsync(request.Id, token);
        await fixture.WaitForRunsAsync(1);
        fixture.Runner.End(new(0, ""));
        await fixture.WaitForAsync(request.Id, ScriptRequestState.Succeeded);

        (HttpStatusCode again, string body) = await fixture.ApproveAsync(request.Id, token);
        for (int attempt = 0; attempt < 100 && body.Contains("script_runner_busy"); attempt++) {
            await Task.Delay(20);
            (again, body) = await fixture.ApproveAsync(request.Id, token);
        }

        Assert.That(again, Is.EqualTo(HttpStatusCode.Conflict), body);
        Assert.That(body, Does.Contain("script_request_not_waiting"));
        Assert.That(fixture.Runner.Runs.Count, Is.EqualTo(1));
        Assert.That((await fixture.RowAsync(request.Id)).State, Is.EqualTo(ScriptRequestState.Succeeded));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task ApproveAsync_WhileAScriptRuns_LeavesTheRequestWaiting() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();
        (ScriptRequestDetails first, string token) = await WaitingAsync(fixture);
        ScriptRequestDetails second = await fixture.RequestAsync();
        await fixture.ApproveAsync(first.Id, token);
        await fixture.WaitForRunsAsync(1);

        (HttpStatusCode status, string body) = await fixture.ApproveAsync(second.Id, token);

        Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), body);
        Assert.That(body, Does.Contain("script_runner_busy"));
        Assert.That((await fixture.RowAsync(second.Id)).State, Is.EqualTo(ScriptRequestState.Waiting));
        Assert.That(fixture.Runner.Runs.Count, Is.EqualTo(1));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task ApproveAsync_SaveFails_StartsNothingAndALaterYesStartsOne() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();
        (ScriptRequestDetails request, string token) = await WaitingAsync(fixture);
        await fixture.Database.DBClient.NonQueryAsync(
            "CREATE TRIGGER refuse_save BEFORE UPDATE ON scriptrequest BEGIN SELECT RAISE(ABORT, 'save refused'); END");

        (HttpStatusCode failed, string body) = await fixture.ApproveAsync(request.Id, token);

        Assert.That(failed, Is.EqualTo(HttpStatusCode.InternalServerError), body);
        Assert.That(fixture.Runner.Runs, Is.Empty);
        Assert.That((await fixture.RowAsync(request.Id)).State, Is.EqualTo(ScriptRequestState.Waiting));

        await fixture.Database.DBClient.NonQueryAsync("DROP TRIGGER refuse_save");
        (HttpStatusCode saved, string accepted) = await fixture.ApproveAsync(request.Id, token);
        await fixture.WaitForRunsAsync(1);

        Assert.That(saved, Is.EqualTo(HttpStatusCode.OK), accepted);
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task StopAsync_WhileAScriptRuns_StoresUnknownAndTells() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();
        (ScriptRequestDetails request, string token) = await WaitingAsync(fixture);
        await fixture.ApproveAsync(request.Id, token);
        await fixture.WaitForRunsAsync(1);

        await fixture.StopAsync();

        Assert.That((await fixture.RowAsync(request.Id)).State, Is.EqualTo(ScriptRequestState.Unknown));
        Assert.That((await fixture.MessagesAsync()).Single().Body, Does.Contain("State: unknown").And.Contain("Look at the target"));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task ExpireAsync_RunOlderThanItsTimeLimit_StoresUnknownAndTellsOnce() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();
        ScriptRequestDetails request = await fixture.RequestAsync();
        IScriptRequestService requests = fixture.Services.GetRequiredService<IScriptRequestService>();
        await MakeRunningSinceAsync(fixture, request.Id, new TimeSpan(0, 10, 59));
        await requests.ExpireAsync(default);
        Assert.That((await fixture.RowAsync(request.Id)).State, Is.EqualTo(ScriptRequestState.Running));
        await MakeRunningSinceAsync(fixture, request.Id, TimeSpan.FromMinutes(11));

        await requests.ExpireAsync(default);
        await requests.FinishAsync(request.Id, new(0, "late"));

        Assert.That((await fixture.RowAsync(request.Id)).State, Is.EqualTo(ScriptRequestState.Unknown));
        Message message = (await fixture.MessagesAsync()).Single();
        Assert.That(message.Body, Does.Contain("Look at the target").And.Not.Contain("late"));
    }
}
