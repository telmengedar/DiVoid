using System.Net;
using Backend.Models.Auth;
using Backend.tests.Fixtures;
using Pooshit.AspNetCore.Services.Errors;
using Pooshit.Http.Paths;
using Pooshit.Json;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Tokens;

namespace Backend.tests.Tests;

/// <summary>Checks which users an API key can be created for over HTTP with authentication enabled.</summary>
[TestFixture, Parallelizable]
public class ApiKeyUserHttpTests {
    static Task<(HttpStatusCode Status, string Body)> Create(EnrollmentFixture fixture, string user) =>
        fixture.Send(HttpMethod.Post, Rest.Path("api", "apikeys"), fixture.AdminKey, $$"""{{{user}}"permissions":["read"]}""");

    static Task<long> CountAllKeys(EnrollmentFixture fixture) => fixture.Database.Load<ApiKey>(DB.Count()).ExecuteScalarAsync<long>();

    [Test, Parallelizable]
    public async Task CreateApiKey_WithoutUserId_IsRefusedAndCreatesNothing([Values] bool postgres, [Values("", "\"userId\":null,")] string user) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        long before = await CountAllKeys(fixture);

        (HttpStatusCode status, string body) = await Create(fixture, user);

        Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), body);
        ErrorResponse error = Json.Read<ErrorResponse>(body);
        Assert.That(error.Code, Is.EqualTo("badparameter"));
        Assert.That(error.Text, Does.Contain("userId"));
        Assert.That(await CountAllKeys(fixture), Is.EqualTo(before));
    }

    [Test, Parallelizable]
    public async Task CreateApiKey_UnknownUser_IsRefusedAndCreatesNothing([Values] bool postgres, [Values(0L, 987654L)] long userId) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        long before = await CountAllKeys(fixture);

        (HttpStatusCode status, string body) = await Create(fixture, $"\"userId\":{userId},");

        Assert.That(status, Is.EqualTo(HttpStatusCode.NotFound), body);
        ErrorResponse error = Json.Read<ErrorResponse>(body);
        Assert.That(error.Text, Does.Contain("User").And.Contain(userId.ToString()));
        Assert.That(await CountAllKeys(fixture), Is.EqualTo(before));
    }

    [Test, Parallelizable]
    public async Task CreateApiKey_DisabledUser_CreatesKeyWhichWorksOnceEnabled([Values] bool postgres) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        long userId = await fixture.Feed.AddUserAsync();
        (HttpStatusCode disabled, string disabledBody) = await fixture.Patch(Rest.Path("api", "users", userId.ToString()), "/enabled", false);
        Assert.That(disabled, Is.EqualTo(HttpStatusCode.OK), disabledBody);

        (HttpStatusCode status, string body) = await Create(fixture, $"\"userId\":{userId},");

        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
        string key = Json.Read<ApiKeyDetails>(body).PlaintextKey;
        await fixture.AssertNoLogin(key);
        (HttpStatusCode enabled, string enabledBody) = await fixture.Patch(Rest.Path("api", "users", userId.ToString()), "/enabled", true);
        Assert.That(enabled, Is.EqualTo(HttpStatusCode.OK), enabledBody);
        await fixture.LoggedIn(key);
    }
}
