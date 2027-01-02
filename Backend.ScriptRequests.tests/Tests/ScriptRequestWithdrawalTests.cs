using System.Net;
using Backend.Models.ScriptRequests;
using Backend.Models.Users;
using Backend.Services.ScriptRequests;
using Backend.tests.Fixtures;
using Microsoft.Extensions.DependencyInjection;
using Pooshit.Http;
using Pooshit.Http.Paths;
using Pooshit.Json;
using Pooshit.Ocelot.Clients;

namespace Backend.tests.Tests;

/// <summary>Who can take a request back, and what that does.</summary>
[TestFixture, Parallelizable]
public sealed class ScriptRequestWithdrawalTests {
    static long[] Ids(string page) => Json.Read<Dictionary<string, object>>(page)["result"] is object[] rows
        ? rows.Cast<Dictionary<string, object>>().Select(row => Convert.ToInt64(row["id"])).ToArray()
        : [];

    static async Task<long[]> ListedAsync(ScriptRequestFixture fixture, string state) {
        (HttpStatusCode status, string body) = await fixture.SendAsync(HttpMethod.Get,
            Rest.PathQuery(new QueryParameters("state", state), TestSetup.BaseUrl, "api/script-requests"), fixture.AgentKey);
        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
        return Ids(body);
    }

    [TestCase(false), Parallelizable, Category("Unit")]
    [TestCase(true)]
    public async Task WithdrawAsync_RequesterKey_EndsTheRequestWithoutDecisionOrMessage(bool postgres) {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(postgres);
        long id = (await fixture.RequestAsync()).Id;

        (HttpStatusCode status, string body) = await fixture.WithdrawAsync(id, fixture.AgentKey);

        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
        ScriptRequestDetails answer = Json.Read<ScriptRequestDetails>(body);
        Assert.That(answer.State, Is.EqualTo(ScriptRequestState.Withdrawn));
        Assert.That(answer.Reason, Is.EqualTo("release"));
        Assert.That((await fixture.ReadAsync(id)).State, Is.EqualTo(ScriptRequestState.Withdrawn));
        ScriptRequest row = await fixture.RowAsync(id);
        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Withdrawn));
        Assert.That(row.DecidedBy, Is.Null);
        Assert.That(row.DecidedAt, Is.Null);
        Assert.That(row.Refusal, Is.Null);
        Assert.That(row.FinishedAt, Is.Null);
        Assert.That(await ListedAsync(fixture, "waiting"), Is.Empty);
        Assert.That(await ListedAsync(fixture, "withdrawn"), Is.EqualTo(new[] { id }));
        Assert.That(await fixture.MessagesAsync(), Is.Empty);
        Assert.That(fixture.Logs.Messages, Has.Some.EqualTo($"event=script-request.withdraw id={id} requester={fixture.AgentId}"));
    }

    [TestCase(false), Parallelizable, Category("Unit")]
    [TestCase(true)]
    public async Task WithdrawAsync_OneOfSeveralWaiting_LeavesTheOthers(bool postgres) {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(postgres);
        long own = (await fixture.RequestAsync()).Id;
        long withdrawn = (await fixture.RequestAsync()).Id;
        long foreign = (await fixture.RequestAsync(requesterId: 1000)).Id;

        (HttpStatusCode status, string body) = await fixture.WithdrawAsync(withdrawn, fixture.AgentKey);

        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
        Assert.That((await fixture.RowAsync(withdrawn)).State, Is.EqualTo(ScriptRequestState.Withdrawn));
        Assert.That((await fixture.RowAsync(own)).State, Is.EqualTo(ScriptRequestState.Waiting));
        Assert.That((await fixture.RowAsync(foreign)).State, Is.EqualTo(ScriptRequestState.Waiting));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task WithdrawAsync_RequesterBrowserLogin_EndsTheRequest() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();
        long id = (await fixture.RequestAsync()).Id;

        (HttpStatusCode status, string body) = await fixture.WithdrawAsync(id, fixture.Token(fixture.AgentId));

        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
        Assert.That((await fixture.RowAsync(id)).State, Is.EqualTo(ScriptRequestState.Withdrawn));
    }

    [TestCase("other key"), Parallelizable, Category("Unit")]
    [TestCase("admin key")]
    [TestCase("releaser browser login")]
    public async Task WithdrawAsync_AnybodyElse_IsForbidden(string caller) {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();
        long id = (await fixture.RequestAsync()).Id;
        await fixture.Database.Update<User>().Set(u => u.Permissions == "[\"admin\"]").Where(u => u.Id == fixture.ReleaserId).ExecuteAsync();
        string bearer = caller switch {
            "other key" => await fixture.AddKeyAsync(await fixture.AddUserAsync("other", "write"), "write"),
            "admin key" => await fixture.AddKeyAsync(await fixture.AddUserAsync("admin", "admin"), "admin"),
            _ => fixture.Token(fixture.ReleaserId)
        };

        (HttpStatusCode status, string body) = await fixture.WithdrawAsync(id, bearer);

        Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden), body);
        Assert.That(body, Does.Contain("Only the requester"));
        Assert.That((await fixture.RowAsync(id)).State, Is.EqualTo(ScriptRequestState.Waiting));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task WithdrawAsync_RequesterKeyWithoutWrite_IsForbidden() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();
        long id = (await fixture.RequestAsync()).Id;
        string key = await fixture.AddKeyAsync(fixture.AgentId, "read");
        Assert.That((await fixture.SendAsync(HttpMethod.Get, ScriptRequestFixture.Url(id.ToString()), key)).Status,
            Is.EqualTo(HttpStatusCode.OK));

        (HttpStatusCode status, string body) = await fixture.WithdrawAsync(id, key);

        Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden), body);
        Assert.That((await fixture.RowAsync(id)).State, Is.EqualTo(ScriptRequestState.Waiting));
    }

    [TestCase(ScriptRequestState.Refused), Parallelizable, Category("Unit")]
    [TestCase(ScriptRequestState.Running)]
    [TestCase(ScriptRequestState.Expired)]
    [TestCase(ScriptRequestState.Waiting)]
    [TestCase(ScriptRequestState.Withdrawn)]
    [Description("The case Waiting is a request past its deadline which the expiry job has not marked yet.")]
    public async Task WithdrawAsync_NotWaiting_Conflicts(ScriptRequestState stored) {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(expiryWorker: false);
        long id = (await fixture.RequestAsync()).Id;
        switch (stored) {
            case ScriptRequestState.Refused:
                await fixture.RefuseAsync(id, fixture.Token(fixture.ReleaserId));
                break;
            case ScriptRequestState.Running:
                await fixture.ApproveAsync(id, fixture.Token(fixture.ReleaserId));
                break;
            case ScriptRequestState.Expired:
                await fixture.MakeDueAsync(id);
                await fixture.Services.GetRequiredService<IScriptRequestService>().ExpireAsync(default);
                break;
            case ScriptRequestState.Waiting:
                await fixture.MakeDueAsync(id);
                break;
            case ScriptRequestState.Withdrawn:
                await fixture.WithdrawAsync(id, fixture.AgentKey);
                break;
        }

        Assert.That((await fixture.RowAsync(id)).State, Is.EqualTo(stored));

        (HttpStatusCode status, string body) = await fixture.WithdrawAsync(id, fixture.AgentKey);

        Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), body);
        Assert.That(body, Does.Contain("script_request_not_waiting"));
        Assert.That((await fixture.RowAsync(id)).State, Is.EqualTo(stored));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task WithdrawAsync_UnknownId_IsNotFound() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();

        (HttpStatusCode status, string body) = await fixture.WithdrawAsync(4711, fixture.AgentKey);

        Assert.That(status, Is.EqualTo(HttpStatusCode.NotFound), body);
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task ApproveAsync_WithdrawnRequest_ConflictsAndStartsNothing() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();
        long id = (await fixture.RequestAsync()).Id;
        Assert.That((await fixture.WithdrawAsync(id, fixture.AgentKey)).Status, Is.EqualTo(HttpStatusCode.OK));

        (HttpStatusCode status, string body) = await fixture.ApproveAsync(id, fixture.Token(fixture.ReleaserId));

        Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), body);
        Assert.That(body, Does.Contain("script_request_not_waiting"));
        Assert.That(fixture.Runner.Runs, Is.Empty);
        Assert.That((await fixture.RowAsync(id)).State, Is.EqualTo(ScriptRequestState.Withdrawn));
    }

    [TestCase(false), Parallelizable, Category("Unit")]
    [TestCase(true)]
    public async Task WithdrawAsync_TogetherWithAYes_OneWins(bool postgres) {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(postgres);
        long id = (await fixture.RequestAsync()).Id;
        string token = fixture.Token(fixture.ReleaserId);

        Task<(HttpStatusCode Status, string Body)> withdrawal = Task.Run(() => fixture.WithdrawAsync(id, fixture.AgentKey));
        Task<(HttpStatusCode Status, string Body)> approval = Task.Run(() => fixture.ApproveAsync(id, token));
        await Task.WhenAll(withdrawal, approval);
        bool ran = approval.Result.Status == HttpStatusCode.OK;
        await fixture.WaitForRunsAsync(ran ? 1 : 0);

        Assert.That(new[] { withdrawal.Result.Status, approval.Result.Status },
            Is.EquivalentTo(new[] { HttpStatusCode.OK, HttpStatusCode.Conflict }));
        Assert.That((await fixture.RowAsync(id)).State,
            Is.EqualTo(ran ? ScriptRequestState.Running : ScriptRequestState.Withdrawn));
    }

    [Test, Parallelizable, Category("Unit")]
    [Description("A Yes which lands between the check and the write wins. Needs PostgreSQL: a row lock holds the write back.")]
    public async Task WithdrawAsync_YesCommittedBeforeTheWrite_Conflicts() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(true, expiryWorker: false);
        long id = (await fixture.RequestAsync()).Id;
        using Transaction yes = fixture.Database.Transaction();
        await fixture.Database.Update<ScriptRequest>().Set(r => r.State == ScriptRequestState.Running).Where(r => r.Id == id)
            .ExecuteAsync(yes);
        Task<(HttpStatusCode Status, string Body)> withdrawal = fixture.WithdrawAsync(id, fixture.AgentKey);
        long blocked = 0;
        for (int attempt = 0; attempt < 500 && blocked == 0; attempt++) {
            await Task.Delay(20);
            blocked = Convert.ToInt64(await fixture.Database.DBClient.ScalarAsync(
                "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'"));
        }

        Assert.That(blocked, Is.EqualTo(1));

        yes.Commit();
        (HttpStatusCode status, string body) = await withdrawal;

        Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), body);
        Assert.That(body, Does.Contain("script_request_not_waiting"));
        Assert.That((await fixture.RowAsync(id)).State, Is.EqualTo(ScriptRequestState.Running));
    }

    [TestCase(0, ScriptRequestState.Waiting), Parallelizable, Category("Unit")]
    [TestCase(1, ScriptRequestState.Refused)]
    [TestCase(2, ScriptRequestState.Expired)]
    [TestCase(3, ScriptRequestState.Running)]
    [TestCase(4, ScriptRequestState.Succeeded)]
    [TestCase(5, ScriptRequestState.Failed)]
    [TestCase(6, ScriptRequestState.Unknown)]
    [TestCase(7, ScriptRequestState.Withdrawn)]
    [Description("Stored rows hold the number, so a state keeps its number.")]
    public async Task GetAsync_StoredStateNumber_ReadsAsThatState(int number, ScriptRequestState expected) {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(expiryWorker: false);
        long id = (await fixture.RequestAsync()).Id;
        ScriptRequestState stored = (ScriptRequestState)number;
        await fixture.Database.Update<ScriptRequest>().Set(r => r.State == stored).Where(r => r.Id == id).ExecuteAsync();

        ScriptRequestDetails read = await fixture.ReadAsync(id);

        Assert.That(read.State, Is.EqualTo(expected));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task CreateAsync_AfterAWithdrawal_TakesTheFreedPlace() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();
        long id = (await fixture.RequestAsync()).Id;
        for (int i = 0; i < 14; i++)
            await fixture.RequestAsync();
        (HttpStatusCode full, string refused) = await fixture.PromoteAsync();
        Assert.That(full, Is.EqualTo(HttpStatusCode.Conflict), refused);
        Assert.That((await fixture.WithdrawAsync(id, fixture.AgentKey)).Status, Is.EqualTo(HttpStatusCode.OK));

        (HttpStatusCode status, string body) = await fixture.PromoteAsync();

        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
    }
}
