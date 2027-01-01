using System.Net;
using System.Security.Claims;
using Backend.Auth;
using Backend.Errors.Exceptions;
using Backend.Models.Messages;
using Backend.Models.ScriptRequests;
using Backend.Models.Users;
using Backend.Services.ScriptRequests;
using Backend.tests.Fixtures;
using Microsoft.Extensions.DependencyInjection;
using Pooshit.Http.Paths;

namespace Backend.tests.Tests;

/// <summary>Who can say No, and what a No does.</summary>
[TestFixture, Parallelizable]
public sealed class ScriptRequestDecisionTests {
    [TestCase(false), Parallelizable, Category("Unit")]
    [TestCase(true)]
    public async Task RefuseAsync_ReleaserToken_StoresTheNoAndTellsTheRequester(bool postgres) {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(postgres);
        ScriptRequestDetails request = await fixture.RequestAsync("[divoid]");

        (HttpStatusCode status, string body) = await fixture.RefuseAsync(request.Id, fixture.Token(fixture.ReleaserId));

        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
        ScriptRequest row = await fixture.RowAsync(request.Id);
        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Refused));
        Assert.That(row.DecidedBy, Is.EqualTo(fixture.ReleaserId));
        Assert.That(row.Refusal, Is.EqualTo("not today"));
        Message message = (await fixture.MessagesAsync()).Single();
        Assert.That(message.RecipientId, Is.EqualTo(fixture.AgentId));
        Assert.That(message.AuthorId, Is.EqualTo(fixture.ReleaserId));
        Assert.That(message.Subject, Is.EqualTo($"[divoid] script request {request.Id}: refused"));
        Assert.That(message.Body, Is.EqualTo(
            $"Script request {request.Id} was not run.\nState: refused\nPage: /script-requests/{request.Id}"));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RefuseAsync_AdminApiKeyOfTheReleaser_IsForbidden() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();
        ScriptRequestDetails request = await fixture.RequestAsync();
        await fixture.Database.Update<User>().Set(u => u.Permissions == "[\"admin\"]").Where(u => u.Id == 1).ExecuteAsync();
        string key = await fixture.AddKeyAsync(fixture.ReleaserId, "admin");
        Assert.That((await fixture.SendAsync(HttpMethod.Get, ScriptRequestFixture.Url(), key)).Status, Is.EqualTo(HttpStatusCode.OK));

        (HttpStatusCode status, string body) = await fixture.RefuseAsync(request.Id, key);

        Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden), body);
        Assert.That(body, Does.Contain("browser login"));
        Assert.That((await fixture.RowAsync(request.Id)).State, Is.EqualTo(ScriptRequestState.Waiting));
        Assert.That(await fixture.MessagesAsync(), Is.Empty);
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RefuseAsync_UnlistedUserAfterAdminKeyAttempts_IsForbidden() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();
        ScriptRequestDetails request = await fixture.RequestAsync();
        long outsider = await fixture.AddUserAsync("outsider", "admin");
        string admin = await fixture.AddKeyAsync(outsider, "admin");

        (HttpStatusCode setting, string _) = await fixture.SendAsync(HttpMethod.Put,
            Rest.Path(TestSetup.BaseUrl, "api/settings", "Scripts:Releasers"), admin, $"[{outsider}]");
        (HttpStatusCode status, string body) = await fixture.RefuseAsync(request.Id, fixture.Token(outsider));

        Assert.That(setting, Is.Not.EqualTo(HttpStatusCode.OK));
        Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden), body);
        Assert.That(body, Does.Contain("release list"));
        Assert.That((await fixture.RowAsync(request.Id)).State, Is.EqualTo(ScriptRequestState.Waiting));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RefuseAsync_TokenClaimingTheReleasersId_IsForbidden() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();
        ScriptRequestDetails request = await fixture.RequestAsync();

        (HttpStatusCode status, string body) = await fixture.RefuseAsync(request.Id, fixture.Token(fixture.AgentId,
            new Claim("divoid.augmented", "1"), new Claim("divoid.user_id", fixture.ReleaserId.ToString()), new Claim("permission", "admin")));

        Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden), body);
        Assert.That(body, Does.Contain("release list"));
        Assert.That((await fixture.RowAsync(request.Id)).State, Is.EqualTo(ScriptRequestState.Waiting));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RefuseAsync_DisabledListedUser_Throws() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();
        ScriptRequestDetails request = await fixture.RequestAsync();
        await fixture.Database.Update<User>().Set(u => u.Enabled == false).Where(u => u.Id == 1).ExecuteAsync();
        ClaimsPrincipal caller = new([
            new ClaimsIdentity(DiVoidBearer.ValidatedJwtIdentityType),
            new ClaimsIdentity([new Claim(ClaimsExtensions.DivoidUserIdClaimType, "1")], "augmented")
        ]);

        AuthorizationFailedException failure = Assert.ThrowsAsync<AuthorizationFailedException>(() =>
            fixture.Services.GetRequiredService<IScriptRequestService>().RefuseAsync(caller, request.Id, null))!;

        Assert.That(failure.Message, Does.Contain("disabled"));
        Assert.That((await fixture.RowAsync(request.Id)).State, Is.EqualTo(ScriptRequestState.Waiting));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RefuseAsync_AlreadyRefused_ConflictsAndTellsOnce() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();
        ScriptRequestDetails request = await fixture.RequestAsync();
        string token = fixture.Token(fixture.ReleaserId);
        Assert.That((await fixture.RefuseAsync(request.Id, token)).Status, Is.EqualTo(HttpStatusCode.OK));

        (HttpStatusCode status, string body) = await fixture.RefuseAsync(request.Id, token);

        Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), body);
        Assert.That(body, Does.Contain("script_request_not_waiting"));
        Assert.That((await fixture.MessagesAsync()).Count, Is.EqualTo(1));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RefuseAsync_UnknownRequest_IsNotFound() {
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();

        (HttpStatusCode status, string body) = await fixture.RefuseAsync(4711, fixture.Token(fixture.ReleaserId));

        Assert.That(status, Is.EqualTo(HttpStatusCode.NotFound), body);
    }
}
