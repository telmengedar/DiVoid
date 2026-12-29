using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Backend.Models.Auth;
using Backend.tests.Fixtures;
using Pooshit.AspNetCore.Services.Errors;
using Pooshit.Http.Paths;
using Pooshit.Json;
using Pooshit.Ocelot.Entities;

namespace Backend.tests.Tests;

/// <summary>Checks creating API keys which end by themselves over HTTP with authentication enabled.</summary>
[TestFixture, Parallelizable]
public class ApiKeyExpiryHttpTests {
    static DateTime InOneHour() {
        DateTime now = DateTime.UtcNow.AddHours(1);
        return new(now.Year, now.Month, now.Day, now.Hour, now.Minute, now.Second, DateTimeKind.Utc);
    }

    static string Format(DateTime moment, string format) => moment.ToString(format, CultureInfo.InvariantCulture);

    static Task<(HttpStatusCode Status, string Body)> Create(EnrollmentFixture fixture, long userId, string expiry) =>
        fixture.Send(HttpMethod.Post, Rest.Path("api", "apikeys"), fixture.AdminKey, $$"""{"userId":{{userId}},"permissions":["read"]{{expiry}}}""");

    static string Expiry(string json) => $$""","expiresAt":{{json}}""";

    static Task<ApiKey> Row(EnrollmentFixture fixture, long apiKeyId) => fixture.Database.Load<ApiKey>().Where(k => k.Id == apiKeyId).ExecuteEntityAsync();

    static string ExpiryText(string body) => Regex.Match(body, "\"expiresAt\":\"([^\"]+)\"").Groups[1].Value;

    static DateTime AsUtc(string text) => DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal).UtcDateTime;

    static async Task AssertStoredAndReturned(EnrollmentFixture fixture, long userId, string sent, DateTime expected) {
        (HttpStatusCode status, string body) = await Create(fixture, userId, Expiry($"\"{sent}\""));
        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
        ApiKeyDetails created = Json.Read<ApiKeyDetails>(body);
        (HttpStatusCode readStatus, string read) = await fixture.Send(HttpMethod.Get, Rest.Path("api", "apikeys", created.Id.ToString()), fixture.AdminKey);
        Assert.That(readStatus, Is.EqualTo(HttpStatusCode.OK), read);

        Assert.That(ExpiryText(body), Does.EndWith("Z"), body);
        Assert.That(AsUtc(ExpiryText(body)), Is.EqualTo(expected));
        Assert.That(AsUtc(ExpiryText(read)), Is.EqualTo(expected), read);
        Assert.That((await Row(fixture, created.Id!.Value)).ExpiresAt, Is.EqualTo(expected));
        await fixture.LoggedIn(created.PlaintextKey);
    }

    [Test, Parallelizable]
    public async Task CreateApiKey_FutureExpiry_StoresAndReturnsItAsUtc([Values] bool postgres) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        long userId = await fixture.Feed.AddUserAsync();
        DateTime expected = InOneHour();

        await AssertStoredAndReturned(fixture, userId, Format(expected, "yyyy-MM-ddTHH:mm:ssZ"), expected);

        Assert.That(fixture.Logged("event=apikey.created", "ExpiresAt").Last(), Is.EqualTo(expected));
    }

    [Test, Parallelizable]
    public async Task CreateApiKey_ExpiryWithOffset_IsTheSameMoment([Values] bool postgres) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        long userId = await fixture.Feed.AddUserAsync();
        DateTime expected = InOneHour();

        await AssertStoredAndReturned(fixture, userId, Format(expected.AddHours(2), "yyyy-MM-ddTHH:mm:ss") + "+02:00", expected);
    }

    [Test, Parallelizable]
    public async Task CreateApiKey_ExpiryWithoutOffset_IsReadAsUtc([Values] bool postgres) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        long userId = await fixture.Feed.AddUserAsync();
        DateTime expected = InOneHour();

        await AssertStoredAndReturned(fixture, userId, Format(expected, "yyyy-MM-ddTHH:mm:ss"), expected);
    }

    [Test, Parallelizable]
    public async Task CreateApiKey_PastExpiry_IsRefusedAndCreatesNothing(
        [Values] bool postgres,
        [Values("\"2020-01-01T00:00:00Z\"", "3600")] string expiry) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        long userId = await fixture.Feed.AddUserAsync();

        (HttpStatusCode status, string body) = await Create(fixture, userId, Expiry(expiry));

        Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), body);
        ErrorResponse error = Json.Read<ErrorResponse>(body);
        Assert.That(error.Code, Is.EqualTo("badparameter"));
        Assert.That(error.Text, Does.Contain("expiresAt"));
        Assert.That(await fixture.CountKeys(userId), Is.Zero);
    }

    [Test, Parallelizable]
    public async Task CreateApiKey_KeyWithExpiry_WorksUntilItEnds([Values] bool postgres) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        long userId = await fixture.Feed.AddUserAsync();
        DateTime expiresAt = DateTime.UtcNow.AddSeconds(5);
        (HttpStatusCode status, string body) = await Create(fixture, userId, Expiry($"\"{Format(expiresAt, "O")}\""));
        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
        string key = Json.Read<ApiKeyDetails>(body).PlaintextKey;

        await fixture.LoggedIn(key);
        await Task.Delay(expiresAt - DateTime.UtcNow + TimeSpan.FromMilliseconds(200));

        await fixture.AssertNoLogin(key);
    }

    [Test, Parallelizable]
    public async Task CreateApiKey_WithoutExpiry_NeverEnds([Values] bool postgres, [Values("", ",\"expiresAt\":null")] string expiry) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        long userId = await fixture.Feed.AddUserAsync();

        (HttpStatusCode status, string body) = await Create(fixture, userId, expiry);

        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
        ApiKeyDetails created = Json.Read<ApiKeyDetails>(body);
        Assert.That(created.ExpiresAt, Is.Null);
        Assert.That((await Row(fixture, created.Id!.Value)).ExpiresAt, Is.Null);
        await fixture.LoggedIn(created.PlaintextKey);
    }
}
