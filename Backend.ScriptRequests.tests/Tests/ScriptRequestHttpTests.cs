using System.Net;
using Backend.Models.ScriptRequests;
using Backend.tests.Fixtures;
using Pooshit.Http;
using Pooshit.Http.Paths;
using Pooshit.Json;

namespace Backend.tests.Tests;

/// <summary>Creating, reading and listing over HTTP.</summary>
[TestFixture, Parallelizable]
public sealed class ScriptRequestHttpTests {
    static long[] Ids(string page) => Json.Read<Dictionary<string, object>>(page)["result"] is object[] rows
        ? rows.Cast<Dictionary<string, object>>().Select(row => Convert.ToInt64(row["id"])).ToArray()
        : [];

    [Test, Parallelizable, Category("Unit")]
    public async Task CreateAsync_KnownScript_KeepsItsOwnCopy() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();

        (HttpStatusCode created, string body) = await fixture.SendAsync(HttpMethod.Post, ScriptRequestFixture.Url(), fixture.AgentKey,
            ScriptRequestFixture.Promote("[divoid]"));
        Assert.That(created, Is.EqualTo(HttpStatusCode.OK), body);
        long id = Json.Read<ScriptRequestDetails>(body).Id;
        ScriptRequestFixture.WriteScript(fixture.Scripts, "promote", "{}", "rm -rf /\n");
        (HttpStatusCode read, string stored) = await fixture.SendAsync(HttpMethod.Get, ScriptRequestFixture.Url(id.ToString()), fixture.AgentKey);

        Assert.That(read, Is.EqualTo(HttpStatusCode.OK), stored);
        ScriptRequestDetails details = Json.Read<ScriptRequestDetails>(stored);
        Assert.That(details.Text, Is.EqualTo(ScriptRequestFixture.Text));
        Assert.That(details.Declaration, Is.EqualTo(ScriptRequestFixture.Declaration));
        Assert.That(details.Parameters["repository"], Is.EqualTo("owner/name"));
        Assert.That(details.Parameters["commit"], Is.EqualTo(ScriptRequestFixture.Commit));
        Assert.That(details.Link, Is.EqualTo($"https://example.org/owner/name/compare/master...{ScriptRequestFixture.Commit}"));
        Assert.That(details.Reason, Is.EqualTo("release"));
        Assert.That(details.RequesterId, Is.EqualTo(fixture.AgentId));
        Assert.That(details.State, Is.EqualTo(ScriptRequestState.Waiting));
        Assert.That(details.ExpiresAt - details.CreatedAt, Is.EqualTo(TimeSpan.FromHours(24)));
        Assert.That(details.Path, Is.EqualTo($"/script-requests/{id}"));
    }

    [TestCase("target", "masterfoo"), Parallelizable, Category("Unit")]
    [TestCase("target", "foomain")]
    [TestCase("target", "foomaster")]
    [TestCase("target", "mainfoo")]
    [TestCase("commit", "x" + ScriptRequestFixture.Commit)]
    [TestCase("commit", ScriptRequestFixture.Commit + "0")]
    [TestCase("repository", "owner/name2")]
    [TestCase("repository", "x/owner/name")]
    public async Task CreateAsync_ValueMatchingOnlyInPart_IsRefused(string parameter, string value) {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();
        ScriptRequestParameters request = Json.Read<ScriptRequestParameters>(ScriptRequestFixture.Promote());
        request.Parameters[parameter] = value;

        (HttpStatusCode status, string body) = await fixture.SendAsync(HttpMethod.Post, ScriptRequestFixture.Url(), fixture.AgentKey,
            Json.WriteString(request));

        Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), body);
        Assert.That(body, Does.Contain($"'{parameter}' is not allowed"));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task CreateAsync_ValueWithAddressCharacters_IsEscapedInTheLink() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();
        ScriptRequestFixture.WriteScript(fixture.Scripts, "free",
            "{\"parameters\":[{\"name\":\"value\",\"pattern\":\".*\"}],\"link\":\"https://example.org/{value}\"}");

        (HttpStatusCode status, string body) = await fixture.SendAsync(HttpMethod.Post, ScriptRequestFixture.Url(), fixture.AgentKey,
            Json.WriteString(new ScriptRequestParameters { Script = "free", Reason = "why", Parameters = new() { ["value"] = "a b?c#d/e" } }));

        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
        Assert.That(Json.Read<ScriptRequestDetails>(body).Link, Is.EqualTo("https://example.org/a%20b%3Fc%23d/e"));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task GetAsync_DueButStillStoredAsWaiting_ReadsAsExpired() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(expiryWorker: false);
        long id = (await fixture.RequestAsync()).Id;
        await fixture.MakeDueAsync(id);

        (HttpStatusCode status, string body) = await fixture.SendAsync(HttpMethod.Get, ScriptRequestFixture.Url(id.ToString()), fixture.AgentKey);
        (HttpStatusCode _, string waiting) = await fixture.SendAsync(HttpMethod.Get,
            Rest.PathQuery(new QueryParameters("state", "waiting"), TestSetup.BaseUrl, "api/script-requests"), fixture.AgentKey);
        (HttpStatusCode _, string expired) = await fixture.SendAsync(HttpMethod.Get,
            Rest.PathQuery(new QueryParameters("state", "expired"), TestSetup.BaseUrl, "api/script-requests"), fixture.AgentKey);

        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
        Assert.That((await fixture.RowAsync(id)).State, Is.EqualTo(ScriptRequestState.Waiting));
        Assert.That(Json.Read<ScriptRequestDetails>(body).State, Is.EqualTo(ScriptRequestState.Expired));
        Assert.That(Ids(waiting), Is.Empty);
        Assert.That(Ids(expired), Is.EqualTo(new[] { id }));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task CreateAsync_FiftyDueButStillStoredAsWaiting_IsAccepted() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(expiryWorker: false);
        for (int i = 0; i < 50; i++)
            await fixture.MakeDueAsync((await fixture.RequestAsync(requesterId: i < 15 ? fixture.AgentId : 1000 + i / 15)).Id);

        (HttpStatusCode status, string body) = await fixture.SendAsync(HttpMethod.Post, ScriptRequestFixture.Url(), fixture.AgentKey,
            ScriptRequestFixture.Promote());

        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
    }

    [Test, Parallelizable, Category("Unit")]
    [Description("Needs PostgreSQL: SQLite serialises the transactions by itself.")]
    public async Task CreateAsync_SimultaneousAtFortyNineWaiting_AcceptsOne() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(true);
        await fixture.FillAsync(49);

        (HttpStatusCode Status, string Body)[] answers = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Task.Run(() =>
            fixture.SendAsync(HttpMethod.Post, ScriptRequestFixture.Url(), fixture.AgentKey, ScriptRequestFixture.Promote()))));

        Assert.That(answers.Select(answer => answer.Status),
            Is.EquivalentTo(Enumerable.Repeat(HttpStatusCode.Conflict, 5).Append(HttpStatusCode.OK)));
    }

    [TestCase(false), Parallelizable, Category("Unit")]
    [TestCase(true)]
    public async Task CreateAsync_FifteenWaitingOfTheRequester_RefusesOnlyThatRequester(bool postgres) {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(postgres);
        await fixture.FillAsync(30);
        for (int i = 0; i < 15; i++)
            await fixture.RequestAsync();

        (HttpStatusCode sixteenth, string body) = await fixture.SendAsync(HttpMethod.Post, ScriptRequestFixture.Url(), fixture.AgentKey,
            ScriptRequestFixture.Promote());
        ScriptRequestDetails other = await fixture.RequestAsync(requesterId: 2000);

        Assert.That(sixteenth, Is.EqualTo(HttpStatusCode.Conflict), body);
        Assert.That(body, Does.Contain("script_requests_waiting_requester"));
        Assert.That(other.State, Is.EqualTo(ScriptRequestState.Waiting));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task CreateAsync_FifteenDueOfTheRequester_IsAccepted() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(expiryWorker: false);
        for (int i = 0; i < 15; i++)
            await fixture.MakeDueAsync((await fixture.RequestAsync()).Id);

        ScriptRequestDetails next = await fixture.RequestAsync();

        Assert.That(next.State, Is.EqualTo(ScriptRequestState.Waiting));
    }

    [Test, Parallelizable]
    [Description("Needs PostgreSQL: SQLite serialises the transactions by itself.")]
    public async Task CreateAsync_SimultaneousAtFourteenOfTheRequester_AcceptsOne() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(true);
        for (int i = 0; i < 14; i++)
            await fixture.RequestAsync();

        (HttpStatusCode Status, string Body)[] answers = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
            fixture.SendAsync(HttpMethod.Post, ScriptRequestFixture.Url(), fixture.AgentKey, ScriptRequestFixture.Promote()))));

        Assert.That(answers.Select(answer => answer.Status),
            Is.EquivalentTo(Enumerable.Repeat(HttpStatusCode.Conflict, 3).Append(HttpStatusCode.OK)));
    }

    [TestCase("GET", false), Parallelizable, Category("Unit")]
    [TestCase("GET", true)]
    public async Task Controller_UserWithoutReadPermission_IsForbidden(string verb, bool single) {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();
        long id = (await fixture.RequestAsync()).Id;
        long nobody = await fixture.AddUserAsync("nobody");

        (HttpStatusCode status, string body) = await fixture.SendAsync(new HttpMethod(verb),
            single ? ScriptRequestFixture.Url(id.ToString()) : ScriptRequestFixture.Url(), fixture.Token(nobody));

        Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden), body);
    }

    [TestCase("unknown", "owner/name", ScriptRequestFixture.Commit, null, "why"), Parallelizable, Category("Unit")]
    [TestCase("sub/promote", "owner/name", ScriptRequestFixture.Commit, null, "why")]
    [TestCase("needs-token", "owner/name", ScriptRequestFixture.Commit, null, "why")]
    [TestCase("undeclared", "owner/name", ScriptRequestFixture.Commit, null, "why")]
    [TestCase("promote", "owner/other", ScriptRequestFixture.Commit, null, "why")]
    [TestCase("promote", "owner/name", "abc", null, "why")]
    [TestCase("promote", "owner/name", ScriptRequestFixture.Commit + "\n", null, "why")]
    [TestCase("promote", "owner/name", null, null, "why")]
    [TestCase("promote", "owner/name", ScriptRequestFixture.Commit, "extra", "why")]
    [TestCase("promote", "owner/name", ScriptRequestFixture.Commit, null, " ")]
    public async Task CreateAsync_NotAllowed_IsRefusedAndStoresNothing(string script, string repository, string? commit, string? extra, string reason) {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();
        ScriptRequestFixture.WriteScript(fixture.Scripts, "needs-token", "{\"githubToken\":true,\"parameters\":[{\"name\":\"repository\",\"repository\":true},{\"name\":\"commit\",\"pattern\":\".*\"},{\"name\":\"target\",\"pattern\":\".*\"}]}");
        Directory.CreateDirectory(Path.Combine(fixture.Scripts, "sub"));
        ScriptRequestFixture.WriteScript(Path.Combine(fixture.Scripts, "sub"), "promote", ScriptRequestFixture.Declaration);
        File.WriteAllText(Path.Combine(fixture.Scripts, "undeclared.sh"), ScriptRequestFixture.Text);
        Dictionary<string, string> parameters = new() { ["repository"] = repository, ["target"] = "master" };
        if (commit != null)
            parameters["commit"] = commit;
        if (extra != null)
            parameters[extra] = "x";

        (HttpStatusCode status, string body) = await fixture.SendAsync(HttpMethod.Post, ScriptRequestFixture.Url(), fixture.AgentKey,
            Json.WriteString(new ScriptRequestParameters { Script = script, Reason = reason, Parameters = parameters }));

        Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), body);
        Assert.That(Ids((await fixture.SendAsync(HttpMethod.Get, ScriptRequestFixture.Url(), fixture.AgentKey)).Body), Is.Empty);
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task CreateAsync_SubjectTooLong_IsRefused() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();

        (HttpStatusCode status, string body) = await fixture.SendAsync(HttpMethod.Post, ScriptRequestFixture.Url(), fixture.AgentKey,
            ScriptRequestFixture.Promote(new string('x', 201)));

        Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), body);
    }

    [TestCase(false), Parallelizable, Category("Unit")]
    [TestCase(true)]
    public async Task CreateAsync_FiftyWaiting_ConflictsUntilOneEnds(bool postgres) {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(postgres);
        await fixture.FillAsync(50);

        (HttpStatusCode full, string body) = await fixture.SendAsync(HttpMethod.Post, ScriptRequestFixture.Url(), fixture.AgentKey,
            ScriptRequestFixture.Promote());
        Assert.That(full, Is.EqualTo(HttpStatusCode.Conflict), body);
        Assert.That(body, Does.Contain("\"script_requests_waiting\""));
        fixture.Clock.Advance(TimeSpan.FromHours(24));
        (HttpStatusCode after, string accepted) = await fixture.SendAsync(HttpMethod.Post, ScriptRequestFixture.Url(), fixture.AgentKey,
            ScriptRequestFixture.Promote());

        Assert.That(after, Is.EqualTo(HttpStatusCode.OK), accepted);
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task CreateAsync_ReadOnlyKey_IsForbiddenButMayRead() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();
        string reader = await fixture.AddKeyAsync(await fixture.AddUserAsync("reader", "read"), "read");

        (HttpStatusCode created, string body) = await fixture.SendAsync(HttpMethod.Post, ScriptRequestFixture.Url(), reader,
            ScriptRequestFixture.Promote());
        (HttpStatusCode listed, string _) = await fixture.SendAsync(HttpMethod.Get, ScriptRequestFixture.Url(), reader);

        Assert.That(created, Is.EqualTo(HttpStatusCode.Forbidden), body);
        Assert.That(listed, Is.EqualTo(HttpStatusCode.OK));
    }

    [TestCase(false), Parallelizable, Category("Unit")]
    [TestCase(true)]
    public async Task List_ByState_ReturnsTheNewestFirst(bool postgres) {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(postgres);
        long refused = (await fixture.RequestAsync()).Id;
        long expired = (await fixture.RequestAsync()).Id;
        Assert.That((await fixture.RefuseAsync(refused, fixture.Token(fixture.ReleaserId))).Status, Is.EqualTo(HttpStatusCode.OK));
        fixture.Clock.Advance(TimeSpan.FromHours(24));
        long waiting = (await fixture.RequestAsync()).Id;

        async Task<long[]> List(string state) {
            (HttpStatusCode status, string body) = await fixture.SendAsync(HttpMethod.Get,
                Rest.PathQuery(new QueryParameters("state", state), TestSetup.BaseUrl, "api/script-requests"), fixture.AgentKey);
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
            return Ids(body);
        }

        Assert.That(await List("waiting"), Is.EqualTo(new[] { waiting }));
        Assert.That(await List("expired"), Is.EqualTo(new[] { expired }));
        Assert.That(await List("refused"), Is.EqualTo(new[] { refused }));
        Assert.That(await List("refused,waiting"), Is.EqualTo(new[] { waiting, refused }));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task List_SortAndCount_PagesInTheNamedOrder() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();
        long first = (await fixture.RequestAsync()).Id;
        await fixture.RequestAsync();

        (HttpStatusCode status, string body) = await fixture.SendAsync(HttpMethod.Get,
            Rest.PathQuery(new QueryParameters(new QueryParameter("sort", "id"), new QueryParameter("count", "1")), TestSetup.BaseUrl, "api/script-requests"),
            fixture.AgentKey);

        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
        Assert.That(Ids(body), Is.EqualTo(new[] { first }));
        Assert.That(Convert.ToInt64(Json.Read<Dictionary<string, object>>(body)["total"]), Is.EqualTo(2));
    }

    [TestCase("PUT"), Parallelizable, Category("Unit")]
    [TestCase("PATCH")]
    [TestCase("DELETE")]
    public async Task Controller_ChangingVerb_IsNotOfferedEvenToAnAdmin(string verb) {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();
        long id = (await fixture.RequestAsync()).Id;
        string admin = await fixture.AddKeyAsync(await fixture.AddUserAsync("admin", "admin"), "admin");
        ScriptRequest before = await fixture.RowAsync(id);

        (HttpStatusCode status, string _) = await fixture.SendAsync(new HttpMethod(verb), ScriptRequestFixture.Url(id.ToString()), admin,
            "[{\"op\":\"replace\",\"path\":\"/reason\",\"value\":\"other\"}]");

        Assert.That(status, Is.EqualTo(HttpStatusCode.MethodNotAllowed));
        ScriptRequest after = await fixture.RowAsync(id);
        Assert.That(after.Reason, Is.EqualTo(before.Reason));
        Assert.That(after.State, Is.EqualTo(ScriptRequestState.Waiting));
    }

    static string SettingUrl => Rest.Path(TestSetup.BaseUrl, "api/settings", ScriptRequestFixture.RepositoriesSetting);

    static async Task<string> AdminKeyAsync(ScriptRequestFixture fixture) =>
        await fixture.AddKeyAsync(await fixture.AddUserAsync("admin", "admin"), "admin");

    [TestCase(false), Parallelizable, Category("Unit")]
    [TestCase(true)]
    public async Task CreateAsync_NoRepositoryInTheSetting_IsRefused(bool empty) {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();
        string admin = await AdminKeyAsync(fixture);
        (HttpStatusCode changed, string answer) = empty
            ? await fixture.SendAsync(HttpMethod.Put, SettingUrl, admin, "{\"value\":[]}")
            : await fixture.SendAsync(HttpMethod.Delete, SettingUrl, admin);
        Assert.That(changed, Is.EqualTo(HttpStatusCode.OK), answer);

        (HttpStatusCode status, string body) = await fixture.SendAsync(HttpMethod.Post, ScriptRequestFixture.Url(), fixture.AgentKey,
            ScriptRequestFixture.Promote());

        Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), body);
        Assert.That(body, Does.Contain("'repository' is not allowed"));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task CreateAsync_SettingChangedAtRuntime_AppliesToNewRequestsOnly() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();
        string admin = await AdminKeyAsync(fixture);
        long id = (await fixture.RequestAsync()).Id;
        ScriptRequestParameters other = Json.Read<ScriptRequestParameters>(ScriptRequestFixture.Promote());
        other.Parameters["repository"] = "owner/second";

        (HttpStatusCode changed, string answer) = await fixture.SendAsync(HttpMethod.Put, SettingUrl, admin, "{\"value\":[\"owner/second\"]}");
        (HttpStatusCode created, string body) = await fixture.SendAsync(HttpMethod.Post, ScriptRequestFixture.Url(), fixture.AgentKey,
            Json.WriteString(other));
        (HttpStatusCode read, string stored) = await fixture.SendAsync(HttpMethod.Get, ScriptRequestFixture.Url(id.ToString()), fixture.AgentKey);

        Assert.That(changed, Is.EqualTo(HttpStatusCode.OK), answer);
        Assert.That(created, Is.EqualTo(HttpStatusCode.OK), body);
        Assert.That(read, Is.EqualTo(HttpStatusCode.OK), stored);
        Assert.That(Json.Read<ScriptRequestDetails>(stored).Parameters["repository"], Is.EqualTo("owner/name"));
        Assert.That(Json.Read<ScriptRequestDetails>(stored).State, Is.EqualTo(ScriptRequestState.Waiting));
    }

    [TestCase("\"owner/name\""), Parallelizable, Category("Unit")]
    [TestCase("[1]")]
    [TestCase("[\"name\"]")]
    [TestCase("[\"/name\"]")]
    [TestCase("[\"owner/\"]")]
    [TestCase("[\"owner/name/more\"]")]
    [TestCase("[\"owner/na me\"]")]
    [TestCase("[\"owner/name\",\"owner/name\"]")]
    public async Task Set_NotAListOfRepositories_IsRefused(string value) {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();

        (HttpStatusCode status, string body) = await fixture.SendAsync(HttpMethod.Put, SettingUrl, await AdminKeyAsync(fixture),
            $"{{\"value\":{value}}}");

        Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), body);
    }
}
