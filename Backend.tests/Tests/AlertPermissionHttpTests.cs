using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Backend.Models.Auth;
using Backend.tests.Fixtures;
using Pooshit.Http;
using Pooshit.Http.Paths;

namespace Backend.tests.Tests;

/// <summary>What a key with the alert permission reaches through the core service.</summary>
[TestFixture, Parallelizable]
public sealed class AlertPermissionHttpTests {

    [TestCase("GET", "api/users/me", null, TestName = "DefaultPolicy_AlertKeyReadsOwnUser_Forbidden"), Parallelizable]
    [TestCase("PATCH", "api/users/me", "[{\"op\":\"replace\",\"path\":\"/homeNodeId\",\"value\":1}]", TestName = "DefaultPolicy_AlertKeyPatchesOwnUser_Forbidden")]
    [TestCase("GET", "api/nodes", null, TestName = "ReadPolicy_AlertKey_Forbidden")]
    [TestCase("POST", "api/messages", "{\"recipientId\":1,\"subject\":\"s\",\"body\":\"b\"}", TestName = "WritePolicy_AlertKey_Forbidden")]
    [TestCase("POST", "api/apikeys/enrollments", "{\"name\":\"x\"}", TestName = "EnrollPolicy_AlertKey_Forbidden")]
    [TestCase("GET", "api/apikeys", null, TestName = "AdminPolicy_AlertKey_Forbidden")]
    [TestCase("GET", "api/nothing-with-a-named-right", null, TestName = "FallbackPolicy_AlertKey_Forbidden")]
    public async Task HandleRequirementAsync_AlertKey_Forbidden(string method, string path, string? body) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(false);
        long user = await fixture.Feed.AddUserAsync();
        string key = await fixture.AddKeyAsync(user, "alert");

        (HttpStatusCode status, string answer) = await fixture.Send(new HttpMethod(method), path, key, body);

        Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden), answer);
        Assert.That(answer, Does.Contain("authorization_missingscope"));
    }

    [Test, Parallelizable]
    [Description("A key without any permission still reads its own user and passes the fallback rule.")]
    public async Task DefaultPolicy_KeyWithoutPermissions_Passes() {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(false);
        long user = await fixture.Feed.AddUserAsync();
        ApiKeyDetails key = await fixture.Feed.AddKeyAsync(user, ["read"]);
        (HttpStatusCode patched, string patchAnswer) = await fixture.Patch($"api/apikeys/{key.Id}", "/permissions", Array.Empty<string>());
        Assert.That(patched, Is.EqualTo(HttpStatusCode.OK), patchAnswer);

        Assert.That((await fixture.LoggedIn(key.PlaintextKey)).Permissions, Is.Empty);
        (HttpStatusCode status, string answer) = await fixture.Send(HttpMethod.Get, "api/nothing-with-a-named-right", key.PlaintextKey);
        Assert.That(status, Is.EqualTo(HttpStatusCode.NotFound), answer);
    }

    [Test, Parallelizable]
    [Description("Basic authentication with a valid key logs in nowhere outside the alert rule.")]
    public async Task DefaultPolicy_BasicCredentials_Unauthorized() {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(false);
        string key = await fixture.AddKeyAsync(await fixture.Feed.AddUserAsync(), "read", "write");
        IHttpService http = fixture.Feed.HttpService();
        using HttpRequestMessage request = new(HttpMethod.Get, Rest.Path(TestSetup.BaseUrl, "api/users/me"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("name:" + key)));

        using HttpResponseMessage response = await http.Send<HttpResponseMessage>(request, null);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(response.Headers.WwwAuthenticate.Single().Scheme, Is.EqualTo("Bearer"));
    }

    [TestCase("alert", "read"), Parallelizable]
    [TestCase("admin", "alert")]
    [TestCase("alert", "alert")]
    public async Task CreateApiKey_AlertCombined_Refused(string first, string second) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(false);
        long user = await fixture.Feed.AddUserAsync();

        ArgumentException refused = Assert.ThrowsAsync<ArgumentException>(() => fixture.Feed.AddKeyAsync(user, [first, second]))!;

        Assert.That(refused.Message, Does.Contain("stands alone"));
        Assert.That(await fixture.CountKeys(user), Is.Zero);
    }

    [Test, Parallelizable]
    public async Task CreateEnrollment_EnrollerAsksForAlert_Forbidden() {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(false);
        string enroller = await fixture.AddKeyAsync(await fixture.Feed.AddUserAsync(), "enroll");

        (HttpStatusCode status, string answer) = await fixture.Enroll(enroller, new EnrollmentParameters { Name = "alert-sender", Permissions = ["alert"] });

        Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden), answer);
        Assert.That(await fixture.CountUsers("alert-sender"), Is.Zero);
    }
}
