using System.Net;
using System.Security.Claims;
using Backend.Auth;
using Backend.Models.Auth;
using Backend.Models.Messages;
using Backend.tests.Fixtures;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Pooshit.Http.Paths;
using Pooshit.Json;

namespace Backend.tests.Tests;

/// <summary>What a key with the message permission does through the core service.</summary>
[TestFixture, Parallelizable]
public sealed class MessagePermissionHttpTests {

    static async Task<long> SendAsync(EnrollmentFixture fixture, string key, long recipient) {
        (HttpStatusCode status, string body) = await fixture.Send(HttpMethod.Post, "api/messages", key,
            Json.WriteString(new MessageDetails { RecipientId = recipient, Subject = "subject", Body = "body" }, JsonOptions.RestApi));
        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
        return Json.Read<MessageDetails>(body).Id!.Value;
    }

    [Test, Parallelizable]
    public async Task Create_MessageKey_SendsAsItsUser() {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(false);
        long user = await fixture.Feed.AddUserAsync();
        long other = await fixture.Feed.AddUserAsync();
        string key = await fixture.AddKeyAsync(user, "message");

        long id = await SendAsync(fixture, key, other);

        (HttpStatusCode status, string body) = await fixture.Send(HttpMethod.Get, Rest.Path("api", "messages", id), key);
        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
        Assert.That(Json.Read<MessageDetails>(body).AuthorId, Is.EqualTo(user));
    }

    [Test, Parallelizable]
    public async Task ListPaged_MessageKeyAskingForAnotherUser_ReturnsOnlyOwnMessages() {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(false);
        long user = await fixture.Feed.AddUserAsync();
        long other = await fixture.Feed.AddUserAsync();
        string key = await fixture.AddKeyAsync(user, "message");
        string otherKey = await fixture.AddKeyAsync(other, "message");
        long received = await SendAsync(fixture, otherKey, user);
        long foreign = await SendAsync(fixture, otherKey, other);

        (HttpStatusCode status, string body) = await fixture.Send(HttpMethod.Get, "api/messages", key);
        (HttpStatusCode asked, string answer) = await fixture.Send(HttpMethod.Get, Rest.PathQuery(new QueryParameters("recipientId", other), "api", "messages"), key);
        (HttpStatusCode read, string refusal) = await fixture.Send(HttpMethod.Get, Rest.Path("api", "messages", foreign), key);

        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
        Assert.That(body, Does.Contain($"\"id\":{received}").And.Not.Contain($"\"id\":{foreign}"));
        Assert.That(asked, Is.EqualTo(HttpStatusCode.OK), answer);
        Assert.That(answer, Does.Not.Contain($"\"id\":{foreign}"));
        Assert.That(read, Is.EqualTo(HttpStatusCode.NotFound), refusal);
    }

    [Test, Parallelizable]
    public async Task DeleteById_MessageKey_DeletesReceivedButNotSent() {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(false);
        long user = await fixture.Feed.AddUserAsync();
        long other = await fixture.Feed.AddUserAsync();
        string key = await fixture.AddKeyAsync(user, "message");
        long received = await SendAsync(fixture, await fixture.AddKeyAsync(other, "message"), user);
        long sent = await SendAsync(fixture, key, other);

        (HttpStatusCode deleted, string body) = await fixture.Send(HttpMethod.Delete, Rest.Path("api", "messages", received), key);
        (HttpStatusCode recalled, string refusal) = await fixture.Send(HttpMethod.Delete, Rest.Path("api", "messages", sent), key);

        Assert.That(deleted, Is.EqualTo(HttpStatusCode.OK), body);
        Assert.That(recalled, Is.EqualTo(HttpStatusCode.NotFound), refusal);
    }

    [TestCase("GET", "api/users/me", TestName = "HandleAuthenticateAsync_MessageKeyReadsOwnUser_Forbidden"), Parallelizable]
    [TestCase("GET", "api/nodes", TestName = "HandleAuthenticateAsync_MessageKeyListsNodes_Forbidden")]
    [TestCase("GET", "api/v1/messagechanges", TestName = "HandleAuthenticateAsync_MessageKeyOpensMessageStream_Forbidden")]
    [TestCase("GET", "api/nothing-here", TestName = "HandleAuthenticateAsync_MessageKeyOnUnknownRoute_Forbidden")]
    [TestCase("PUT", "api/messages", TestName = "HandleAuthenticateAsync_MessageKeyWithUnknownVerb_Forbidden")]
    public async Task HandleAuthenticateAsync_MessageKey_Forbidden(string method, string path) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(false);
        string key = await fixture.AddKeyAsync(await fixture.Feed.AddUserAsync(), "message");

        (HttpStatusCode status, string answer) = await fixture.Send(new HttpMethod(method), path, key);

        Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden), answer);
        Assert.That(answer, Does.Contain("only sends, lists, reads and deletes messages"));
    }

    [TestCase("read"), Parallelizable]
    [TestCase("write")]
    public async Task HandleRequirementAsync_MessagePermissionOutsideMessageKeyRoute_NotGranted(string required) {
        PermissionRequirement requirement = new(required);
        ClaimsPrincipal caller = new(new ClaimsIdentity([new Claim("permission", "message")], "test"));
        AuthorizationHandlerContext context = new([requirement], caller, new DefaultHttpContext());

        await new PermissionAuthorizationHandler().HandleAsync(context);

        Assert.That(context.HasSucceeded, Is.False);
    }

    [TestCase("message", "read"), Parallelizable]
    [TestCase("write", "message")]
    [TestCase("admin", "message")]
    [TestCase("message", "message")]
    public async Task CreateApiKey_MessageCombined_Refused(string first, string second) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(false);
        long user = await fixture.Feed.AddUserAsync();

        (HttpStatusCode status, string answer) = await fixture.Send(HttpMethod.Post, "api/apikeys", fixture.AdminKey,
            Json.WriteString(new ApiKeyParameters { UserId = user, Permissions = [first, second] }, JsonOptions.RestApi));

        Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), answer);
        Assert.That(answer, Does.Contain("message permission stands alone"));
        Assert.That(await fixture.CountKeys(user), Is.Zero);
    }

    [Test, Parallelizable]
    public async Task CreateApiKey_MessageAlone_Created() {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(false);
        long user = await fixture.Feed.AddUserAsync();

        (HttpStatusCode status, string answer) = await fixture.Send(HttpMethod.Post, "api/apikeys", fixture.AdminKey,
            Json.WriteString(new ApiKeyParameters { UserId = user, Permissions = ["message"] }, JsonOptions.RestApi));

        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), answer);
        Assert.That(Json.Read<ApiKeyDetails>(answer).Permissions, Is.EqualTo(new[] { "message" }));
    }
}
