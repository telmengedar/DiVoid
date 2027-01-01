using System.Net;
using Backend.Models.ScriptRequests;
using Pooshit.Json;

namespace Backend.tests.Fixtures;

/// <summary>Asks for queries over HTTP and decides them.</summary>
public static class ScriptQueryRequests {
    /// <summary>The body of a request for a query.</summary>
    /// <param name="query">The query.</param>
    /// <param name="access">The access.</param>
    /// <returns>The JSON body.</returns>
    public static string Body(string query, string access = "db") =>
        Json.WriteString(new ScriptRequestParameters { Access = access, Query = query, Reason = "look" });

    /// <summary>The body of a request for a changing query.</summary>
    /// <param name="statement">The statement.</param>
    /// <param name="table">The stated table, null to leave it out.</param>
    /// <param name="rows">The stated number of rows, null to leave it out.</param>
    /// <param name="access">The access.</param>
    /// <returns>The JSON body.</returns>
    public static string ChangeBody(string statement, string? table = "public.item", long? rows = 1, string access = "db") =>
        Json.WriteString(new ScriptRequestParameters { Access = access, Query = statement, Table = table, Rows = rows, Reason = "fix" });

    /// <summary>Asks for a query.</summary>
    /// <param name="fixture">The host.</param>
    /// <param name="body">The body of the request.</param>
    /// <returns>Status and text of the answer.</returns>
    public static Task<(HttpStatusCode Status, string Body)> CreateAsync(ScriptRequestFixture fixture, string body) =>
        fixture.SendAsync(HttpMethod.Post, ScriptRequestFixture.Url(), fixture.AgentKey, body);

    /// <summary>A waiting request for a query.</summary>
    /// <param name="fixture">The host.</param>
    /// <param name="query">The query.</param>
    /// <returns>The request.</returns>
    public static async Task<ScriptRequestDetails> WaitingAsync(ScriptRequestFixture fixture, string query) {
        (HttpStatusCode status, string body) = await CreateAsync(fixture, Body(query));
        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
        return Json.Read<ScriptRequestDetails>(body);
    }

    /// <summary>Says Yes as the releaser.</summary>
    /// <param name="fixture">The host.</param>
    /// <param name="id">The request.</param>
    /// <param name="checksum">The checksum sent along, no body without one.</param>
    /// <returns>Status and text of the answer.</returns>
    public static Task<(HttpStatusCode Status, string Body)> YesAsync(ScriptRequestFixture fixture, long id, string? checksum) =>
        fixture.SendAsync(HttpMethod.Post, ScriptRequestFixture.Url(id.ToString(), "approval"), fixture.Token(fixture.ReleaserId),
            checksum == null ? null : Json.WriteString(new ScriptApproval { Checksum = checksum }));

    /// <summary>A host which offers the database to changing queries.</summary>
    /// <param name="database">The database.</param>
    /// <param name="limits">The limits of a run, the shipped ones without them.</param>
    /// <returns>The host.</returns>
    public static Task<ScriptRequestFixture> ChangingHostAsync(QueryDatabase database, QueryLimits? limits = null) =>
        ScriptRequestFixture.CreateAsync(settings: database.Settings("change"), queryLimits: limits);

    /// <summary>A changing query which was asked for and got its Yes.</summary>
    /// <param name="fixture">The host.</param>
    /// <param name="statement">The statement.</param>
    /// <param name="rows">The stated number of rows.</param>
    /// <param name="table">The stated table.</param>
    /// <returns>The request as it was before the Yes.</returns>
    public static async Task<ScriptRequestDetails> ReleasedAsync(ScriptRequestFixture fixture, string statement, long rows = 1,
        string table = "public.item") {
        (HttpStatusCode created, string answer) = await CreateAsync(fixture, ChangeBody(statement, table, rows));
        Assert.That(created, Is.EqualTo(HttpStatusCode.OK), answer);
        ScriptRequestDetails request = Json.Read<ScriptRequestDetails>(answer);
        (HttpStatusCode status, string body) = await YesAsync(fixture, request.Id, request.Checksum);
        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
        return request;
    }

    /// <summary>A changing query from its request to its end.</summary>
    /// <param name="fixture">The host.</param>
    /// <param name="statement">The statement.</param>
    /// <param name="rows">The stated number of rows.</param>
    /// <param name="table">The stated table.</param>
    /// <returns>The row.</returns>
    public static async Task<ScriptRequest> ChangeAsync(ScriptRequestFixture fixture, string statement, long rows = 1,
        string table = "public.item") =>
        await EndedAsync(fixture, (await ReleasedAsync(fixture, statement, rows, table)).Id);

    /// <summary>Waits until a released request does not run any more.</summary>
    /// <param name="fixture">The host.</param>
    /// <param name="id">The request.</param>
    /// <returns>The row, still running after thirty seconds.</returns>
    public static async Task<ScriptRequest> EndedAsync(ScriptRequestFixture fixture, long id) {
        ScriptRequest row = await fixture.RowAsync(id);
        for (int attempt = 0; attempt < 1500 && row.State == ScriptRequestState.Running; attempt++) {
            await Task.Delay(20);
            row = await fixture.RowAsync(id);
        }

        return row;
    }
}
