using System.Net;
using Backend.Models.ScriptRequests;
using Backend.tests.Fixtures;
using Pooshit.Json;

namespace Backend.tests.Tests;

/// <summary>A change from its request to its Yes, without a database behind it.</summary>
[TestFixture, Parallelizable]
public sealed class ScriptChangeRequestTests {
    static Dictionary<string, string?> Nowhere(string rights = "change") =>
        QueryDatabase.Settings("127.0.0.1", 1, "other", "writer", "database-password-value", rights);

    static async Task<ScriptRequestDetails> WaitingAsync(ScriptRequestFixture fixture, string body) {
        (HttpStatusCode status, string answer) = await ScriptQueryRequests.CreateAsync(fixture, body);
        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), answer);
        return Json.Read<ScriptRequestDetails>(answer);
    }

    [TestCase("UPDATE item SET name = 'x'", "update"), Parallelizable, Category("Unit")]
    [TestCase("INSERT INTO item (id) VALUES (3)", "insert")]
    [TestCase("DELETE FROM item", "delete")]
    public async Task CreateAsync_Change_FreezesStatementTargetKindTableAndRows(string statement, string kind) {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(settings: Nowhere());

        ScriptRequestDetails request = await WaitingAsync(fixture, ScriptQueryRequests.ChangeBody(statement, "public.item", 85));

        ScriptDeclaration declaration = Json.Read<ScriptDeclaration>(request.Declaration);
        Assert.That(request.Text, Is.EqualTo(statement));
        Assert.That(request.Declaration, Does.Contain($"\"Change\":{{\"Kind\":\"{kind}\",\"Table\":\"public.item\",\"Rows\":85}}"));
        Assert.That(declaration.Kind, Is.EqualTo("postgres"));
        Assert.That(declaration.Target.Rights, Is.EqualTo("change"));
        Assert.That(declaration.Change.Kind, Is.EqualTo(kind));
        Assert.That(declaration.Change.Table, Is.EqualTo("public.item"));
        Assert.That(declaration.Change.Rows, Is.EqualTo(85));
        Assert.That(declaration.TimeLimitSeconds, Is.EqualTo(60));
        Assert.That(declaration.MaximumRows, Is.Zero);
        Assert.That(declaration.MaximumBytes, Is.Zero);
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task CreateAsync_ChangeWithSpaceAroundIt_FreezesItAsWritten() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(settings: Nowhere());

        ScriptRequestDetails request = await WaitingAsync(fixture, ScriptQueryRequests.ChangeBody("\n  DELETE FROM item \n"));

        Assert.That(request.Text, Is.EqualTo("\n  DELETE FROM item \n"));
    }

    [TestCase(null, 1L, "schema.name"), Parallelizable, Category("Unit")]
    [TestCase("public.item", null, "how many rows")]
    public async Task CreateAsync_ChangeWithoutTableOrRows_IsRefused(string? table, long? rows, string rule) {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(settings: Nowhere());

        (HttpStatusCode status, string body) = await ScriptQueryRequests.CreateAsync(fixture,
            ScriptQueryRequests.ChangeBody("DELETE FROM item", table, rows));

        Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), body);
        Assert.That(body, Does.Contain(rule));
    }

    [TestCase("public.item", null), Parallelizable, Category("Unit")]
    [TestCase(null, 1L)]
    public async Task CreateAsync_TableOrRowsForAReadingAccess_IsRefused(string? table, long? rows) {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(settings: Nowhere("read"));

        (HttpStatusCode status, string body) = await ScriptQueryRequests.CreateAsync(fixture,
            ScriptQueryRequests.ChangeBody("SELECT 1", table, rows));

        Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), body);
        Assert.That(body, Does.Contain("takes no table and no number of rows"));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task CreateAsync_TableAndRowsForAnApiAccess_AreRefused() {
        using ApiStandIn api = new();
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(api: api);

        (HttpStatusCode status, string body) = await ScriptQueryRequests.CreateAsync(fixture,
            "{\"access\":\"api\",\"reason\":\"r\",\"table\":\"public.item\",\"rows\":1,\"steps\":[{\"method\":\"POST\",\"path\":\"/v1/items\"}]}");

        Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), body);
        Assert.That(body, Does.Contain("takes no table and no number of rows"));
    }

    [TestCase("\"table\":\"public.item\""), Parallelizable, Category("Unit")]
    [TestCase("\"rows\":1")]
    public async Task CreateAsync_TableOrRowsForAKnownScript_IsRefused(string extra) {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(settings: Nowhere());

        (HttpStatusCode status, string body) = await ScriptQueryRequests.CreateAsync(fixture,
            $"{{\"script\":\"promote\",\"reason\":\"r\",{extra}}}");

        Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), body);
        Assert.That(body, Does.Contain("not both"));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task ApproveAsync_ChecksumOfTheSameStatementWithOtherRows_StartsNothing() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(settings: Nowhere());
        ScriptRequestDetails one = await WaitingAsync(fixture, ScriptQueryRequests.ChangeBody("DELETE FROM item", rows: 1));
        ScriptRequestDetails many = await WaitingAsync(fixture, ScriptQueryRequests.ChangeBody("DELETE FROM item", rows: 100));

        (HttpStatusCode status, string body) = await ScriptQueryRequests.YesAsync(fixture, many.Id, one.Checksum);

        Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), body);
        Assert.That(body, Does.Contain("script_request_checksum"));
        Assert.That((await fixture.RowAsync(many.Id)).State, Is.EqualTo(ScriptRequestState.Waiting));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task ApproveAsync_DatabaseNotReached_FailsAndSaysNothingChanged() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(settings: Nowhere());
        ScriptRequestDetails request = await WaitingAsync(fixture, ScriptQueryRequests.ChangeBody("DELETE FROM item"));

        await ScriptQueryRequests.YesAsync(fixture, request.Id, request.Checksum);
        ScriptRequest row = await ScriptQueryRequests.EndedAsync(fixture, request.Id);

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Failed));
        Assert.That(row.Output, Is.EqualTo("DiVoid got no result from the database\nNothing changed."));
    }
}
