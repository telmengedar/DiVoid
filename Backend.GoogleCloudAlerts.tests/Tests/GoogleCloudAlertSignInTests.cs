using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Backend.Models.Auth;
using Backend.Services.Auth;
using Backend.tests.Fixtures;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Pooshit.AspNetCore.Services.Patches;

namespace Backend.tests.Tests;

/// <summary>Signing in to the webhook.</summary>
[TestFixture, Parallelizable]
public sealed class GoogleCloudAlertSignInTests {
    static StringContent Alert() => new(AlertFixture.Body(AlertFixture.Incident()), Encoding.UTF8, "application/json");

    [Test, Parallelizable]
    public async Task HandleChallengeAsync_NoCredentials_AsksForBasicWithoutAWarning() {
        using AlertFixture fixture = await AlertFixture.CreateAsync();

        using HttpResponseMessage response = await fixture.SendAsync(Alert(), null);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(response.Headers.WwwAuthenticate.Single().ToString(), Is.EqualTo("Basic realm=\"DiVoid\""));
        Assert.That(fixture.Logged("event=auth.failed"), Is.Empty);
        Assert.That(await fixture.MessagesAsync(), Is.Empty);
    }

    [Test, Parallelizable]
    public async Task ReadKey_UnknownKey_RefusesWithAWarning() {
        using AlertFixture fixture = await AlertFixture.CreateAsync();

        using HttpResponseMessage response = await fixture.SendAsync(Alert(), fixture.Basic("ABCDEFGHIJKL.ABCDEFGHIJKLMNOPQRSTUVWX"));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(response.Headers.WwwAuthenticate.Single().Scheme, Is.EqualTo("Basic"));
        Assert.That(fixture.Logged("event=auth.failed").Select(entry => entry.Level), Is.EqualTo(new[] { LogLevel.Warning }));
        Assert.That(await fixture.MessagesAsync(), Is.Empty);
    }

    [TestCase("Basic", "%%%not-base64"), Parallelizable]
    [TestCase("Basic", "bm9jb2xvbg==")]
    [TestCase("Basic", "bmFtZTo=")]
    [TestCase("Basic", null)]
    [TestCase("Digest", "anything")]
    public async Task ReadKey_UnreadableCredentials_RefusesWithAWarning(string scheme, string? parameter) {
        using AlertFixture fixture = await AlertFixture.CreateAsync();

        using HttpResponseMessage response = await fixture.SendAsync(Alert(), new AuthenticationHeaderValue(scheme, parameter));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(fixture.Logged("event=auth.failed reason=malformed_basic").Select(entry => entry.Level), Is.EqualTo(new[] { LogLevel.Warning }));
    }

    [Test, Parallelizable]
    [Description("PostgreSQL refuses a NUL in a text, which must not read as the database being down.")]
    public async Task ReadKey_NulInPassword_UnauthorizedWithoutALookup() {
        using AlertFixture fixture = await AlertFixture.CreateAsync(true);

        using HttpResponseMessage response = await fixture.SendAsync(Alert(), fixture.Basic("AB\0C.DEF"));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(fixture.Logged("event=auth.failed reason=malformed_basic").Select(entry => entry.Level), Is.EqualTo(new[] { LogLevel.Warning }));
        Assert.That(fixture.Logged("event=auth.failed reason=lookup_failed"), Is.Empty);
    }

    [Test, Parallelizable]
    public async Task ReadKey_LowerCaseScheme_SignsIn() {
        using AlertFixture fixture = await AlertFixture.CreateAsync();

        using HttpResponseMessage response = await fixture.SendAsync(Alert(), new AuthenticationHeaderValue("basic", fixture.Basic().Parameter));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    [Test, Parallelizable]
    public async Task ReadKey_BearerAlertKey_Unauthorized() {
        using AlertFixture fixture = await AlertFixture.CreateAsync();

        using HttpResponseMessage response = await fixture.SendAsync(Alert(), new AuthenticationHeaderValue("Bearer", fixture.Key));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(response.Headers.WwwAuthenticate.Single().Scheme, Is.EqualTo("Basic"));
        Assert.That(await fixture.MessagesAsync(), Is.Empty);
    }

    [Test, Parallelizable]
    public async Task HandleChallengeAsync_DisabledKey_NamesTheReason() {
        using AlertFixture fixture = await AlertFixture.CreateAsync();
        await fixture.Services.GetRequiredService<IApiKeyService>()
            .UpdateApiKey(fixture.KeyRowId, null, new PatchOperation { Op = "replace", Path = "/enabled", Value = false });

        using HttpResponseMessage response = await fixture.SendAsync(Alert(), fixture.Basic());

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(await response.Content.ReadAsStringAsync(), Does.Contain("API key is disabled"));
    }

    [TestCase("admin"), Parallelizable]
    [TestCase("read")]
    [TestCase("write")]
    [TestCase("enroll")]
    public async Task HandleForbiddenAsync_KeyWithoutAlert_ForbiddenWithAWarning(string permission) {
        using AlertFixture fixture = await AlertFixture.CreateAsync();
        ApiKeyDetails other = await fixture.AddKeyAsync(fixture.SenderId, permission);

        using HttpResponseMessage response = await fixture.SendAsync(Alert(), fixture.Basic(other.PlaintextKey));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(await response.Content.ReadAsStringAsync(), Does.Contain("required permission 'alert'"));
        (LogLevel level, IReadOnlyDictionary<string, object?> fields) = fixture.Logged("event=auth.failed reason=missing_permission").Single();
        Assert.That((level, fields["ApiKeyId"]), Is.EqualTo((LogLevel.Warning, (object?)other.Id.ToString())));
        Assert.That(await fixture.MessagesAsync(), Is.Empty);
    }
}
