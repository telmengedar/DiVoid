using System.Net;
using Backend.Models.ScriptRequests;
using Backend.Services.ScriptRequests;
using Backend.tests.Fixtures;
using Microsoft.Extensions.DependencyInjection;
using Pooshit.Json;
using static Backend.tests.Fixtures.ApiAccesses;

namespace Backend.tests.Tests;

/// <summary>Whether a request holds the script which is shipped, and that no other one starts.</summary>
[TestFixture, Parallelizable]
public sealed class ScriptRequestShippedTests {
    static void Ship(ScriptRequestFixture fixture, string change) {
        string script = Path.Combine(fixture.Scripts, "promote.sh");
        string declaration = Path.Combine(fixture.Scripts, "promote.json");
        switch (change) {
            case "text":
                File.WriteAllText(script, ScriptRequestFixture.Text + "\n");
                break;
            case "declaration":
                File.WriteAllText(declaration, ScriptRequestFixture.Declaration.Replace("600", "599"));
                break;
            case "removed":
                File.Delete(script);
                File.Delete(declaration);
                break;
        }
    }

    static async Task<ScriptRequestDetails> ReadAsync(ScriptRequestFixture fixture, long id) {
        (HttpStatusCode status, string body) = await fixture.SendAsync(HttpMethod.Get, ScriptRequestFixture.Url(id.ToString()), fixture.AgentKey);
        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
        return Json.Read<ScriptRequestDetails>(body);
    }

    [TestCase(false), Parallelizable, Category("Unit")]
    [TestCase(true)]
    public async Task GetAsync_TheShippedScript_SaysShipped(bool postgres) {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(postgres);

        (HttpStatusCode status, string body) = await fixture.SendAsync(HttpMethod.Post, ScriptRequestFixture.Url(), fixture.AgentKey,
            ScriptRequestFixture.Promote());
        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
        ScriptRequestDetails created = Json.Read<ScriptRequestDetails>(body);
        ScriptRequestDetails read = await ReadAsync(fixture, created.Id);
        (HttpStatusCode _, string page) = await fixture.SendAsync(HttpMethod.Get, ScriptRequestFixture.Url(), fixture.AgentKey);

        Assert.That(created.Shipped, Is.True);
        Assert.That(read.Shipped, Is.True);
        Assert.That(page, Does.Contain("\"shipped\":true"));
    }

    [TestCase("text"), Parallelizable, Category("Unit")]
    [TestCase("declaration")]
    [TestCase("removed")]
    public async Task GetAsync_AnotherScriptThanTheShippedOne_SaysNotShipped(string change) {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();
        ScriptRequestDetails request = await fixture.RequestAsync();
        Assert.That(request.Shipped, Is.True);

        Ship(fixture, change);
        (HttpStatusCode status, string body) = await fixture.SendAsync(HttpMethod.Get,
            ScriptRequestFixture.Url(request.Id.ToString()), fixture.AgentKey);

        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
        Assert.That(body, Does.Contain("\"shipped\":false"));
    }

    [TestCase("text"), Parallelizable, Category("Unit")]
    [TestCase("declaration")]
    [TestCase("removed")]
    public async Task ApproveAsync_AnotherScriptThanTheShippedOne_StartsNothingAndCanBeRefused(string change) {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();
        ScriptRequestDetails request = await fixture.RequestAsync();
        string token = fixture.Token(fixture.ReleaserId);
        Ship(fixture, change);

        (HttpStatusCode status, string body) = await fixture.ApproveAsync(request.Id, token);

        Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), body);
        Assert.That(body, Does.Contain("script_request_script_changed").And.Contain("asked for again"));
        Assert.That((await fixture.RowAsync(request.Id)).State, Is.EqualTo(ScriptRequestState.Waiting));
        Assert.That(fixture.Runner.Runs, Is.Empty);
        Assert.That(await fixture.MessagesAsync(), Is.Empty);
        (HttpStatusCode refused, string answer) = await fixture.RefuseAsync(request.Id, token);
        Assert.That(refused, Is.EqualTo(HttpStatusCode.OK), answer);
        Assert.That((await fixture.MessagesAsync()).Single().RecipientId, Is.EqualTo(fixture.AgentId));
    }

    [TestCase(ScriptRequestState.Succeeded), Parallelizable, Category("Unit")]
    [TestCase(ScriptRequestState.Refused)]
    [TestCase(ScriptRequestState.Expired)]
    public async Task ApproveAsync_NoLongerWaitingAndAnotherScript_SaysItNoLongerWaits(ScriptRequestState ended) {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(expiryWorker: false);
        ScriptRequestDetails request = await fixture.RequestAsync();
        string token = fixture.Token(fixture.ReleaserId);
        switch (ended) {
            case ScriptRequestState.Succeeded:
                await fixture.ApproveAsync(request.Id, token);
                await fixture.WaitForRunsAsync(1);
                fixture.Runner.End(new(0, "promoted\n"));
                await fixture.WaitForAsync(request.Id, ended);
                break;
            case ScriptRequestState.Refused:
                await fixture.RefuseAsync(request.Id, token);
                break;
            case ScriptRequestState.Expired:
                await fixture.MakeDueAsync(request.Id);
                break;
        }

        Assert.That((await ReadAsync(fixture, request.Id)).State, Is.EqualTo(ended));
        Ship(fixture, "text");
        int runs = fixture.Runner.Runs.Count;

        (HttpStatusCode status, string body) = await fixture.ApproveAsync(request.Id, token);

        Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), body);
        Assert.That(body, Does.Contain("script_request_not_waiting"));
        Assert.That(fixture.Runner.Runs.Count, Is.EqualTo(runs));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task GetAsync_FreeChange_SaysNotShipped() {
        using ApiStandIn api = new();
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(api: api);

        ScriptRequestDetails request = await fixture.Services.GetRequiredService<IScriptRequestService>()
            .CreateAsync(fixture.AgentId, new() { Access = "api", Reason = "release", Steps = [Call("POST", "/v1/items", "{}")] });

        Assert.That((await ReadAsync(fixture, request.Id)).Shipped, Is.False);
    }
}
