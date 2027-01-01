using System.Net;
using Backend.Models.ScriptRequests;
using Backend.tests.Fixtures;
using Pooshit.Http.Paths;
using Pooshit.Json;

namespace Backend.tests.Tests;

/// <summary>Who reads the content of a request, and who empties its result.</summary>
[TestFixture, Parallelizable]
public sealed class ScriptRequestAccessTests {
    const string Result = "result-marker-4711";

    static readonly string[] Summary = ["createdAt", "expiresAt", "decidedAt", "finishedAt", "id", "kind", "path", "state"];

    static async Task<long> RanAsync(ScriptRequestFixture fixture) {
        long id = (await fixture.RequestAsync("subject-marker")).Id;
        DateTime now = fixture.Clock.GetUtcNow().UtcDateTime;
        long releaser = fixture.ReleaserId;
        await fixture.Database.Update<ScriptRequest>()
            .Set(r => r.State == ScriptRequestState.Failed, r => r.Output == Result, r => r.ExitCode == 3, r => r.DecidedBy == releaser,
                r => r.DecidedAt == now, r => r.FinishedAt == now, r => r.Refusal == "refusal-marker")
            .Where(r => r.Id == id).ExecuteAsync();
        return id;
    }

    static async Task<string> BearerAsync(ScriptRequestFixture fixture, string who) => who switch {
        "maker-key" => fixture.AgentKey,
        "maker-login" => fixture.Token(fixture.AgentId),
        "releaser-login" => fixture.Token(fixture.ReleaserId),
        "releaser-key" => await fixture.AddKeyAsync(fixture.ReleaserId, "admin"),
        "other-key" => await fixture.AddKeyAsync(await fixture.AddUserAsync("other", "read"), "read"),
        "admin-key" => await fixture.AddKeyAsync(await fixture.AddUserAsync("boss", "admin"), "admin"),
        "admin-login" => fixture.Token(await fixture.AddUserAsync("boss", "admin")),
        _ => throw new ArgumentException(who)
    };

    static async Task<Dictionary<string, object>[]> ShownAsync(ScriptRequestFixture fixture, long id, string bearer) {
        (HttpStatusCode single, string one) = await fixture.SendAsync(HttpMethod.Get, ScriptRequestFixture.Url(id.ToString()), bearer);
        (HttpStatusCode all, string page) = await fixture.SendAsync(HttpMethod.Get, ScriptRequestFixture.Url(), bearer);
        Assert.That(single, Is.EqualTo(HttpStatusCode.OK), one);
        Assert.That(all, Is.EqualTo(HttpStatusCode.OK), page);
        object[] rows = (object[])Json.Read<Dictionary<string, object>>(page)["result"];
        return [Json.Read<Dictionary<string, object>>(one), (Dictionary<string, object>)rows.Single()];
    }

    static string[] Filled(Dictionary<string, object> shown) => shown.Where(field => field.Value != null).Select(field => field.Key).ToArray();

    [TestCase("other-key"), Parallelizable, Category("Unit")]
    [TestCase("admin-key")]
    [TestCase("admin-login")]
    [TestCase("releaser-key")]
    public async Task GetAsync_NeitherRequesterNorReleaserLogin_ShowsIdKindStateAndTimesOnly(string who) {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();
        long id = await RanAsync(fixture);

        Dictionary<string, object>[] shown = await ShownAsync(fixture, id, await BearerAsync(fixture, who));

        foreach (Dictionary<string, object> read in shown) {
            Assert.That(Filled(read), Is.EquivalentTo(Summary));
            Assert.That(Convert.ToInt64(read["id"]), Is.EqualTo(id));
            Assert.That(read["kind"], Is.EqualTo("script"));
        }
    }

    [TestCase("maker-key"), Parallelizable, Category("Unit")]
    [TestCase("maker-login")]
    [TestCase("releaser-login")]
    public async Task GetAsync_RequesterOrReleaserLogin_ShowsTheContent(string who) {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();
        long id = await RanAsync(fixture);

        Dictionary<string, object>[] shown = await ShownAsync(fixture, id, await BearerAsync(fixture, who));

        foreach (Dictionary<string, object> read in shown) {
            Assert.That(read["output"], Is.EqualTo(Result));
            Assert.That(read["text"], Is.EqualTo(ScriptRequestFixture.Text));
            Assert.That(read["kind"], Is.EqualTo("script"));
        }
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task List_SeveralRequesters_ShowsTheContentOfTheOwnOnesOnly() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();
        long own = (await fixture.RequestAsync()).Id;
        long foreign = (await fixture.RequestAsync(requesterId: 1000)).Id;

        (HttpStatusCode status, string page) = await fixture.SendAsync(HttpMethod.Get, ScriptRequestFixture.Url(), fixture.AgentKey);

        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), page);
        Dictionary<long, Dictionary<string, object>> rows = ((object[])Json.Read<Dictionary<string, object>>(page)["result"])
            .Cast<Dictionary<string, object>>().ToDictionary(row => Convert.ToInt64(row["id"]));
        Assert.That(rows[own]["text"], Is.EqualTo(ScriptRequestFixture.Text));
        Assert.That(Filled(rows[foreign]), Is.EquivalentTo(new[] { "createdAt", "expiresAt", "id", "kind", "path", "state" }));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task GetAsync_QueryOfAnother_NamesItsKindAndNothingOfIt() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(
            settings: QueryDatabase.Settings("127.0.0.1", 1, "data", "reader", "unused"));
        ScriptRequestDetails request = await ScriptQueryRequests.WaitingAsync(fixture, "SELECT 'query-marker'");

        Dictionary<string, object>[] shown = await ShownAsync(fixture, request.Id, await BearerAsync(fixture, "admin-key"));

        foreach (Dictionary<string, object> read in shown) {
            Assert.That(read["kind"], Is.EqualTo("postgres"));
            Assert.That(Filled(read), Is.EquivalentTo(new[] { "createdAt", "expiresAt", "id", "kind", "path", "state" }));
        }
    }

    [TestCase("script"), Parallelizable, Category("Unit")]
    [TestCase("requesterid")]
    [TestCase("output")]
    [TestCase("text")]
    public async Task List_SortByAHiddenField_IsRefused(string field) {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();

        (HttpStatusCode status, string body) = await fixture.SendAsync(HttpMethod.Get,
            Rest.PathQuery(new QueryParameters("sort", field), TestSetup.BaseUrl, "api/script-requests"), fixture.AgentKey);

        Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), body);
    }

    [Test, Parallelizable, Category("Unit")]
    public void FieldNames_SortableFields_AreNoneOfTheWithheldOnes() =>
        Assert.That(new ScriptRequestMapper().FieldNames, Is.EquivalentTo(new[] { "id", "createdat" }));

    static Task<(HttpStatusCode Status, string Body)> EmptyAsync(ScriptRequestFixture fixture, long id, string? bearer) =>
        fixture.SendAsync(HttpMethod.Delete, ScriptRequestFixture.Url(id.ToString(), "output"), bearer);

    [TestCase(ScriptRequestState.Failed, false), Parallelizable, Category("Unit")]
    [TestCase(ScriptRequestState.Failed, true)]
    [TestCase(ScriptRequestState.Succeeded, false)]
    [TestCase(ScriptRequestState.Unknown, false)]
    [TestCase(ScriptRequestState.Waiting, false)]
    [TestCase(ScriptRequestState.Refused, false)]
    [TestCase(ScriptRequestState.Expired, false)]
    public async Task EmptyOutputAsync_ReleaserLogin_RemovesTheResultAndKeepsTheRecord(ScriptRequestState state, bool postgres) {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(postgres);
        long id = await RanAsync(fixture);
        long untouched = await RanAsync(fixture);
        await fixture.Database.Update<ScriptRequest>().Set(r => r.State == state).Where(r => r.Id == id).ExecuteAsync();
        ScriptRequest before = await fixture.RowAsync(id);
        Assert.That(before.Output, Is.EqualTo(Result));

        (HttpStatusCode status, string body) = await EmptyAsync(fixture, id, fixture.Token(fixture.ReleaserId));

        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
        Assert.That(Json.Read<ScriptRequestDetails>(body).Output, Is.Null);
        ScriptRequest after = await fixture.RowAsync(id);
        Assert.That(after.Output, Is.Null);
        Assert.That((after.State, after.Text, after.ExitCode, after.DecidedBy, after.FinishedAt),
            Is.EqualTo((before.State, before.Text, before.ExitCode, before.DecidedBy, before.FinishedAt)));
        Assert.That((await fixture.RowAsync(untouched)).Output, Is.EqualTo(Result));
    }

    [TestCase("maker-key"), Parallelizable, Category("Unit")]
    [TestCase("maker-login")]
    [TestCase("releaser-key")]
    [TestCase("other-key")]
    [TestCase("admin-key")]
    [TestCase("admin-login")]
    public async Task EmptyOutputAsync_NoReleaserLogin_IsForbiddenAndKeepsTheResult(string who) {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();
        long id = await RanAsync(fixture);

        (HttpStatusCode status, string body) = await EmptyAsync(fixture, id, await BearerAsync(fixture, who));

        Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden), body);
        Assert.That((await fixture.RowAsync(id)).Output, Is.EqualTo(Result));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task EmptyOutputAsync_Anonymous_IsUnauthorizedAndKeepsTheResult() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();
        long id = await RanAsync(fixture);

        (HttpStatusCode status, string body) = await EmptyAsync(fixture, id, null);

        Assert.That(status, Is.EqualTo(HttpStatusCode.Unauthorized), body);
        Assert.That((await fixture.RowAsync(id)).Output, Is.EqualTo(Result));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task EmptyOutputAsync_RunningRequest_ConflictsAndKeepsTheProgress() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();
        long id = await RanAsync(fixture);
        await fixture.Database.Update<ScriptRequest>().Set(r => r.State == ScriptRequestState.Running).Where(r => r.Id == id).ExecuteAsync();

        (HttpStatusCode status, string body) = await EmptyAsync(fixture, id, fixture.Token(fixture.ReleaserId));

        Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), body);
        Assert.That(body, Does.Contain("script_request_running"));
        Assert.That((await fixture.RowAsync(id)).Output, Is.EqualTo(Result));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task EmptyOutputAsync_UnknownRequest_IsNotFound() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();

        (HttpStatusCode status, string body) = await EmptyAsync(fixture, 4711, fixture.Token(fixture.ReleaserId));

        Assert.That(status, Is.EqualTo(HttpStatusCode.NotFound), body);
    }
}
