using System.Net;
using Backend.Models.Auth;
using Backend.tests.Fixtures;
using Pooshit.Http.Paths;
using Pooshit.Json;
using Pooshit.Ocelot.Entities;

namespace Backend.tests.Tests;

/// <summary>Checks the ends of API keys on a PostgreSQL database whose time zone is not UTC.</summary>
[TestFixture("Asia/Tokyo"), TestFixture("America/New_York"), Parallelizable]
public class ApiKeyExpiryTimeZoneTests {
    readonly string timeZone;

    public ApiKeyExpiryTimeZoneTests(string timeZone) {
        this.timeZone = timeZone;
    }

    async Task<EnrollmentFixture> Start() {
        EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(true, timeZone: timeZone);
        Assert.That(fixture.Feed.PostgresScalar<string>(
            "SELECT array_to_string(s.setconfig, ',') FROM pg_db_role_setting s JOIN pg_database d ON d.oid = s.setdatabase WHERE d.datname = current_database()"),
            Is.EqualTo($"TimeZone={timeZone}"));
        return fixture;
    }

    static DateTime InHours(int hours) {
        DateTime moment = DateTime.UtcNow.AddHours(hours);
        return new(moment.Ticks - moment.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc);
    }

    static Task<ApiKey> Row(EnrollmentFixture fixture, long apiKeyId) => fixture.Database.Load<ApiKey>().Where(k => k.Id == apiKeyId).ExecuteEntityAsync();

    static string KeyPath(long apiKeyId) => Rest.Path("api", "apikeys", apiKeyId.ToString());

    static async Task End(EnrollmentFixture fixture, long apiKeyId, DateTime moment) {
        (HttpStatusCode status, string body) = await fixture.Patch(KeyPath(apiKeyId), "/expiresAt", moment);
        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
        Assert.That((await Row(fixture, apiKeyId)).ExpiresAt, Is.EqualTo(moment));
    }

    [Test, Parallelizable]
    public async Task CreateApiKey_DatabaseOutsideUtc_StoresTheGivenEnd() {
        using EnrollmentFixture fixture = await Start();
        DateTime end = InHours(1);

        (HttpStatusCode status, string body) = await fixture.Send(HttpMethod.Post, Rest.Path("api", "apikeys"), fixture.AdminKey,
            Json.WriteString(new ApiKeyParameters { UserId = fixture.Feed.OwnerId, Permissions = ["read"], ExpiresAt = end }, JsonOptions.RestApi));

        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
        ApiKeyDetails created = Json.Read<ApiKeyDetails>(body);
        Assert.That((await Row(fixture, created.Id!.Value)).ExpiresAt, Is.EqualTo(end));
        await fixture.LoggedIn(created.PlaintextKey);
    }

    [Test, Parallelizable]
    public async Task CreateEnrollment_DatabaseOutsideUtc_StoresTheAnsweredEnd() {
        using EnrollmentFixture fixture = await Start();

        EnrollmentDetails enrollment = await fixture.Enrolled(new EnrollmentParameters { Name = "Nova" });

        Assert.That((await Row(fixture, enrollment.ApiKeyId)).EnrollmentExpiresAt,
            Is.EqualTo(enrollment.ExpiresAt.ToUniversalTime()).Within(TimeSpan.FromMilliseconds(1)));
    }

    [Test, Parallelizable]
    public async Task HoldsAdminPermission_DatabaseOutsideUtc_CountsAKeyUntilItsEnd() {
        using EnrollmentFixture fixture = await Start();
        long userId = await fixture.Feed.AddUserAsync();
        ApiKeyDetails admin = await fixture.Feed.AddKeyAsync(userId, ["admin"]);

        await End(fixture, admin.Id!.Value, InHours(1));
        bool before = await fixture.Feed.Users.HoldsAdminPermission(userId);
        (HttpStatusCode Status, string Body) refused = await fixture.Enroll(fixture.AdminKey, new EnrollmentParameters { UserId = userId });
        await End(fixture, admin.Id!.Value, InHours(-1));
        bool after = await fixture.Feed.Users.HoldsAdminPermission(userId);
        (HttpStatusCode Status, string Body) allowed = await fixture.Enroll(fixture.AdminKey, new EnrollmentParameters { UserId = userId });

        Assert.That(before, Is.True);
        Assert.That(refused.Status, Is.EqualTo(HttpStatusCode.BadRequest), refused.Body);
        Assert.That(after, Is.False);
        Assert.That(allowed.Status, Is.EqualTo(HttpStatusCode.OK), allowed.Body);
    }

    [Test, Parallelizable]
    public async Task ExchangeKey_DatabaseOutsideUtc_KeyBeforeItsEndIsExchanged() {
        using EnrollmentFixture fixture = await Start();
        ApiKeyDetails target = fixture.Feed.Key;
        await End(fixture, target.Id!.Value, InHours(1));
        string key = EnrollmentFixture.NewKey();

        (HttpStatusCode status, string body) = await fixture.Exchange(target.PlaintextKey, key, await fixture.ReleaseFor(target.PlaintextKey));

        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
        await fixture.LoggedIn(key);
    }

    [Test, Parallelizable]
    public async Task RedeemEnrollment_DatabaseOutsideUtc_RowBeforeItsEndIsRedeemed() {
        using EnrollmentFixture fixture = await Start();
        EnrollmentDetails enrollment = await fixture.Enrolled(new EnrollmentParameters { Name = "Nova" });
        await End(fixture, enrollment.ApiKeyId, InHours(1));
        string key = EnrollmentFixture.NewKey();

        (HttpStatusCode status, string body) = await fixture.Redeem(enrollment.Token, key);

        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
        await fixture.LoggedIn(key);
    }
}
