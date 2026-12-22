using System.Net;
using System.Text;
using Backend.Models.Messages;
using Backend.Models.Teams;
using Backend.Models.Users;
using Backend.tests.Fixtures;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Pooshit.AspNetCore.Services.Errors;
using Pooshit.Http.Paths;
using Pooshit.Json;
using Pooshit.Ocelot.Tokens;

namespace Backend.tests.Tests;

/// <summary>Checks Teams operations apply their own authority conditions behind the HTTP gate.</summary>
[TestFixture, Parallelizable]
public sealed class TeamsAuthorityTests {
    static TeamsRoutingFixture Fixture(TeamsRoutingDatabase database, TeamsAccountRevocation revocation) => new(database,
        configureServices: services => services.Configure<MvcOptions>(options => options.Filters.Add(revocation)));

    static async Task<long> Receive(TeamsRoutingFixture fixture, Dictionary<string, object?> activity) {
        using HttpResponseMessage response = await fixture.Host.Post(fixture.Host.Token(), activity);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
        return (await fixture.Database.Entities.Load<Message>().ExecuteEntityAsync()).Id;
    }

    static async Task Status(Task<HttpResponseMessage> request, HttpStatusCode expected) {
        using HttpResponseMessage response = await request;
        Assert.That(response.StatusCode, Is.EqualTo(expected), await response.Content.ReadAsStringAsync());
    }

    static Task<HttpResponseMessage> Register(TeamsApprovalFixture fixture, TeamsApprovalRegistration manifest) =>
        fixture.Routing.Host.Send(HttpMethod.Post, TeamsApprovalFixture.Root, fixture.Registrar.PlaintextKey,
            new StringContent(Json.WriteString(manifest), Encoding.UTF8, "application/json"));

    static async Task<bool> IsDisabled(TeamsRoutingDatabase database, long userId) =>
        !(await database.Entities.Load<User>().Where(user => user.Id == userId).ExecuteEntityAsync()).Enabled;

    /// <summary>Pins that a reply is refused once its recipient's account is disabled, even after the request was authorized.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task ReplyAsync_AccountDisabledAfterAuthorization_RefusesWithoutSending() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        TeamsAccountRevocation revocation = new(database);
        using TeamsRoutingFixture fixture = Fixture(database, revocation);
        long id = await Receive(fixture, TeamsWebhookFixture.Activity());
        revocation.UserId = database.RecipientId;

        await Status(fixture.Reply(id), HttpStatusCode.NotFound);

        Assert.That(await IsDisabled(database, database.RecipientId), Is.True);
        Assert.That(fixture.Host.Connector.Methods, Is.Empty);
        Assert.That((await database.Entities.Load<TeamsMessageOrigin>().ExecuteEntityAsync()).ReplyState, Is.EqualTo(TeamsReplyState.Pending));
    }

    /// <summary>Pins that retained event content is withheld once its recipient's account is disabled, even after the request was authorized.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task GetActivityAsync_AccountDisabledAfterAuthorization_ReturnsNotFound() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        TeamsAccountRevocation revocation = new(database);
        using TeamsRoutingFixture fixture = Fixture(database, revocation);
        Dictionary<string, object?> activity = TeamsWebhookFixture.Activity();
        activity["type"] = "typing";
        long id = await Receive(fixture, activity);
        string path = Rest.Path("api/messages", id, "teams", "activity");
        await Status(fixture.Host.Send(HttpMethod.Get, path, fixture.UserToken(database.RecipientId)), HttpStatusCode.OK);
        revocation.UserId = database.RecipientId;

        await Status(fixture.Host.Send(HttpMethod.Get, path, fixture.UserToken(database.RecipientId)), HttpStatusCode.NotFound);

        Assert.That(await IsDisabled(database, database.RecipientId), Is.True);
    }

    /// <summary>Pins that the directory is withheld once the caller's account is disabled, even after the request was authorized.</summary>
    /// <param name="resource">The directory resource.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase("targets", TestName = "ListTargets_AccountDisabledAfterAuthorization_ReturnsNotFound")]
    [TestCase("people", TestName = "ListPeople_AccountDisabledAfterAuthorization_ReturnsNotFound")]
    [Parallelizable]
    public async Task ListDirectory_AccountDisabledAfterAuthorization_ReturnsNotFound(string resource) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        TeamsAccountRevocation revocation = new(database);
        using TeamsRoutingFixture fixture = Fixture(database, revocation);
        await Receive(fixture, TeamsWebhookFixture.Activity());
        string path = Rest.Path("api/teams", resource);
        using (HttpResponseMessage allowed = await fixture.Host.Send(HttpMethod.Get, path, fixture.UserToken(database.RecipientId))) {
            string body = await allowed.Content.ReadAsStringAsync();
            Assert.That(allowed.StatusCode, Is.EqualTo(HttpStatusCode.OK), body);
            Assert.That(Json.Read<TeamsRegistryPage<Dictionary<string, object>>>(body).Total, Is.EqualTo(1));
        }
        revocation.UserId = database.RecipientId;

        await Status(fixture.Host.Send(HttpMethod.Get, path, fixture.UserToken(database.RecipientId)), HttpStatusCode.NotFound);

        Assert.That(await IsDisabled(database, database.RecipientId), Is.True);
    }

    /// <summary>Pins that a disabled purpose principal invalidates a registered approval and blocks new registrations.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task GetApproval_BoundHandlerDisabled_ReportsInvalidatedBinding() {
        using TeamsApprovalFixture fixture = await TeamsApprovalFixture.Create();
        TeamsApprovalRegistration manifest = fixture.Manifest();
        await Status(Register(fixture, manifest), HttpStatusCode.OK);
        long handler = fixture.Handler.UserId!.Value;
        await fixture.Database.Entities.Update<User>().Set(user => user.Enabled == false).Where(user => user.Id == handler).ExecuteAsync();

        using HttpResponseMessage response = await fixture.Routing.Host.Send(HttpMethod.Get,
            Rest.Path(TeamsApprovalFixture.Root, manifest.ApprovalId), fixture.Verifier.PlaintextKey);

        string body = await response.Content.ReadAsStringAsync();
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), body);
        Assert.That(Json.Read<TeamsApprovalView>(body).Eligibility.Reason, Is.EqualTo("binding_invalidated"));
        await Status(Register(fixture, fixture.Manifest()), HttpStatusCode.Conflict);
    }

    /// <summary>Pins that a known target of a tenant which is no longer allowed cannot be sent to.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task SendAsync_TargetTenantNoLongerAllowed_RejectsWithoutSending() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        Dictionary<string, string?> allowed = new() { ["Teams:AllowedSenderIds:0"] = database.RecipientId.ToString() };
        using (TeamsRoutingFixture ingress = new(database, allowed)) {
            Dictionary<string, object?> activity = TeamsWebhookFixture.Activity();
            activity["conversation"] = new Dictionary<string, object> { ["id"] = "conversation-1", ["conversationType"] = "personal" };
            await Receive(ingress, activity);
        }
        Assert.That(await database.Entities.Load<TeamsTarget>(DB.Count()).ExecuteScalarAsync<long>(), Is.EqualTo(1));
        allowed["Teams:AllowedTenantIds:0"] = "d5e0d1e8-17a0-4dd4-a83b-52ae4e76a4ce";
        using TeamsRoutingFixture fixture = new(database, allowed);
        TeamsSendRequest request = new() {
            SendId = Guid.NewGuid().ToString("D"), Target = new() { ConversationId = "conversation-1" }, Format = "markdown", Text = "report"
        };

        using HttpResponseMessage response = await fixture.Host.Send(HttpMethod.Post, "api/teams/messages", fixture.UserToken(database.RecipientId),
            new StringContent(Json.WriteString(request), Encoding.UTF8, "application/json"));

        string body = await response.Content.ReadAsStringAsync();
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), body);
        Assert.That(Json.Read<ErrorResponse>(body).Code, Is.EqualTo("target-unknown"));
        Assert.That(fixture.Host.Connector.Methods, Is.Empty);
        Assert.That(await database.Entities.Load<TeamsSend>(DB.Count()).ExecuteScalarAsync<long>(), Is.Zero);
    }
}
