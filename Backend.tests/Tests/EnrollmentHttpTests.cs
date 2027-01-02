using System.Net;
using System.Security.Cryptography;
using System.Text;
using Backend.Errors.Exceptions;
using Backend.Models.Auth;
using Backend.Models.Users;
using Backend.Services.Auth;
using Backend.tests.Fixtures;
using Microsoft.Extensions.DependencyInjection;
using Pooshit.AspNetCore.Services.Data;
using Pooshit.AspNetCore.Services.Errors;
using Pooshit.AspNetCore.Services.Patches;
using Pooshit.Http;
using Pooshit.Http.Paths;
using Pooshit.Json;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Tokens;

namespace Backend.tests.Tests;

/// <summary>Checks enrollment and redemption over HTTP with authentication enabled.</summary>
[TestFixture, Parallelizable]
public class EnrollmentHttpTests {
    const string AdminUser = "A user holding admin permission on the account or on any key which has not ended, disabled ones included, cannot be enrolled.";

    static EnrollmentParameters NewUser(string name, params string[] permissions) =>
        new() { Name = name, Permissions = permissions.Length == 0 ? null : permissions };

    static void AssertRefused((HttpStatusCode Status, string Body) answer) {
        Assert.That(answer.Status, Is.EqualTo(HttpStatusCode.Unauthorized), answer.Body);
        ErrorResponse error = Json.Read<ErrorResponse>(answer.Body);
        Assert.That(error.Code, Is.EqualTo("authorization_invalidtoken"));
        Assert.That(error.Text, Is.EqualTo("The enrollment token is not valid"));
    }

    static void AssertStatus((HttpStatusCode Status, string Body) answer, HttpStatusCode expected) =>
        Assert.That(answer.Status, Is.EqualTo(expected), answer.Body);

    static string ErrorText((HttpStatusCode Status, string Body) answer) => Json.Read<ErrorResponse>(answer.Body).Text;

    static Task<ApiKey> Row(EnrollmentFixture fixture, long apiKeyId) => fixture.Database.Load<ApiKey>().Where(k => k.Id == apiKeyId).ExecuteEntityAsync();

    static async Task SetRowExpiry(EnrollmentFixture fixture, long apiKeyId, DateTime? expiry) =>
        Assert.That(await fixture.Database.Update<ApiKey>().Set(k => k.ExpiresAt == expiry).Where(k => k.Id == apiKeyId).ExecuteAsync(), Is.EqualTo(1));

    static async Task ExpireEnrollment(EnrollmentFixture fixture, long apiKeyId) {
        DateTime? past = DateTime.UtcNow.AddSeconds(-1);
        Assert.That(await fixture.Database.Update<ApiKey>().Set(k => k.EnrollmentExpiresAt == past).Where(k => k.Id == apiKeyId).ExecuteAsync(), Is.EqualTo(1));
    }

    static string KeyPath(long apiKeyId) => Rest.Path("api", "apikeys", apiKeyId.ToString());

    static string UserPath(long userId) => Rest.Path("api", "users", userId.ToString());

    [Test, Parallelizable]
    public async Task Redeem_Twice_SecondIsRefused([Values] bool postgres) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        EnrollmentDetails enrollment = await fixture.Enrolled(NewUser("Nova"));
        string first = EnrollmentFixture.NewKey();
        string second = EnrollmentFixture.NewKey();

        AssertStatus(await fixture.Redeem(enrollment.Token, first), HttpStatusCode.OK);
        AssertRefused(await fixture.Redeem(enrollment.Token, second));

        UserDetails me = await fixture.LoggedIn(first);
        Assert.That(me.Id, Is.EqualTo(enrollment.UserId));
        Assert.That(me.Name, Is.EqualTo("Nova"));
        Assert.That(me.Permissions, Is.EquivalentTo(new[] { "read", "write" }));
        await fixture.AssertNoLogin(second);
        Assert.That(await fixture.CountKeys(enrollment.UserId), Is.EqualTo(1));
    }

    [Test, Parallelizable]
    public async Task Redeem_Concurrent_OneWins([Values] bool postgres) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        EnrollmentDetails enrollment = await fixture.Enrolled(NewUser("Nova"));
        string[] keys = Enumerable.Range(0, 6).Select(_ => EnrollmentFixture.NewKey()).ToArray();

        (HttpStatusCode Status, string Body)[] answers = await Task.WhenAll(keys.Select(key => Task.Run(() => fixture.Redeem(enrollment.Token, key))));

        Assert.That(answers.Count(answer => answer.Status == HttpStatusCode.OK), Is.EqualTo(1));
        for (int i = 0; i < keys.Length; i++) {
            if (answers[i].Status == HttpStatusCode.OK) {
                await fixture.LoggedIn(keys[i]);
            } else {
                AssertRefused(answers[i]);
                await fixture.AssertNoLogin(keys[i]);
            }
        }
        Assert.That(await fixture.CountKeys(enrollment.UserId), Is.EqualTo(1));
    }

    [Test, Parallelizable]
    public async Task Redeem_RemovesOldKeysAndClosesStreams([Values] bool postgres) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        long userId = fixture.Feed.OwnerId;
        string old = fixture.Feed.Key.PlaintextKey;
        string other = await fixture.AddKeyAsync(userId, "read");
        await using NodeChangeFeedConnection nodes = await NodeChangeFeedConnection.OpenAsync(fixture.Feed.Host,
            Rest.PathQuery(new QueryParameters("rootNodeId", fixture.Feed.RootId), TestSetup.BaseUrl, "api", "v1", "nodechanges"), old);
        await using NodeChangeFeedConnection inbox = await NodeChangeFeedConnection.OpenAsync(fixture.Feed.Host,
            Rest.Path(TestSetup.BaseUrl, "api", "v1", "messagechanges"), old);
        Assert.That(await nodes.Frame(), Does.StartWith("event:ready\n"));
        Assert.That(await inbox.Frame(), Does.StartWith("event:ready\n"));

        EnrollmentDetails enrollment = await fixture.Enrolled(new EnrollmentParameters { UserId = userId });
        await fixture.LoggedIn(old);
        string key = EnrollmentFixture.NewKey();
        AssertStatus(await fixture.Redeem(enrollment.Token, key), HttpStatusCode.OK);

        Assert.That(await nodes.Frame(), Is.EqualTo("<eof>"));
        Assert.That(await inbox.Frame(), Is.EqualTo("<eof>"));
        await fixture.AssertNoLogin(old);
        await fixture.AssertNoLogin(other);
        Assert.That((await fixture.LoggedIn(key)).Id, Is.EqualTo(userId));
        Assert.That(await fixture.CountKeys(userId), Is.EqualTo(1));
        await fixture.LoggedIn(fixture.AdminKey);
        Assert.That(fixture.Logged("event=enrollment.redeemed", "RemovedKeys"), Is.EqualTo(new object[] { 2L }));
    }

    [Test, Parallelizable]
    public async Task Token_IsNotAnApiKey([Values] bool postgres) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        EnrollmentDetails enrollment = await fixture.Enrolled(NewUser("Nova"));

        await fixture.AssertNoLogin(enrollment.Token);
        (HttpStatusCode Status, string Body) enabled = await fixture.Patch(KeyPath(enrollment.ApiKeyId), "/enabled", true);
        AssertStatus(enabled, HttpStatusCode.BadRequest);
        Assert.That(ErrorText(enabled), Does.StartWith("A waiting enrollment cannot be enabled"));
        await fixture.AssertNoLogin(enrollment.Token);
        AssertStatus(await fixture.Redeem(enrollment.Token, enrollment.Token), HttpStatusCode.BadRequest);
        await fixture.AssertNoLogin(enrollment.Token);

        string key = EnrollmentFixture.NewKey();
        AssertStatus(await fixture.Redeem(enrollment.Token, key), HttpStatusCode.OK);
        await fixture.LoggedIn(key);
        await fixture.AssertNoLogin(enrollment.Token);
    }

    [Test, Parallelizable]
    public async Task Enroll_AdminRightsOrAdminUser_IsRefusedAtCreationAndRedemption(
        [Values] bool postgres,
        [Values("rights", "account", "key", "disabled-key", "ending-key")] string source) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        long userId = await fixture.Feed.AddUserAsync();
        EnrollmentDetails enrollment = await fixture.Enrolled(new EnrollmentParameters { UserId = userId });
        switch (source) {
            case "rights":
                AssertStatus(await fixture.Patch(KeyPath(enrollment.ApiKeyId), "/permissions", new[] { "read", "admin" }), HttpStatusCode.OK);
                break;
            case "account":
                AssertStatus(await fixture.Patch(UserPath(userId), "/permissions", new[] { "admin" }), HttpStatusCode.OK);
                break;
            default:
                ApiKeyDetails admin = await fixture.Feed.AddKeyAsync(userId, ["admin"]);
                if (source == "disabled-key")
                    AssertStatus(await fixture.Patch(KeyPath(admin.Id!.Value), "/enabled", false), HttpStatusCode.OK);
                if (source == "ending-key")
                    await SetRowExpiry(fixture, admin.Id!.Value, DateTime.UtcNow.AddHours(1));
                break;
        }

        string key = EnrollmentFixture.NewKey();
        AssertRefused(await fixture.Redeem(enrollment.Token, key));
        Assert.That(fixture.Logged("event=enrollment.refused", "Reason"), Is.EqualTo(new object[] { "admin" }));
        await fixture.AssertNoLogin(key);
        Assert.That((await Row(fixture, enrollment.ApiKeyId)).Enabled, Is.False);

        (HttpStatusCode Status, string Body) created = source == "rights"
            ? await fixture.Enroll(fixture.AdminKey, new EnrollmentParameters { Name = "Nova", Permissions = ["read", "admin"] })
            : await fixture.Enroll(fixture.AdminKey, new EnrollmentParameters { UserId = userId });
        AssertStatus(created, HttpStatusCode.BadRequest);
        Assert.That(ErrorText(created), Is.EqualTo(source == "rights" ? "An enrollment never grants admin permission." : AdminUser));
        Assert.That(await fixture.CountUsers("Nova"), Is.Zero);
    }

    [Test, Parallelizable]
    public async Task CreateEnrollment_UserWithEndedAdminKey_IsAllowedAndRedemptionRemovesIt([Values] bool postgres, [Values] bool disabled) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        long userId = await fixture.Feed.AddUserAsync();
        ApiKeyDetails admin = await fixture.Feed.AddKeyAsync(userId, ["admin"]);
        await SetRowExpiry(fixture, admin.Id!.Value, DateTime.UtcNow.AddHours(-1));
        if (disabled)
            AssertStatus(await fixture.Patch(KeyPath(admin.Id!.Value), "/enabled", false), HttpStatusCode.OK);
        await fixture.AssertNoLogin(admin.PlaintextKey);

        EnrollmentDetails enrollment = await fixture.Enrolled(new EnrollmentParameters { UserId = userId });
        string key = EnrollmentFixture.NewKey();
        AssertStatus(await fixture.Redeem(enrollment.Token, key), HttpStatusCode.OK);

        Assert.That((await fixture.LoggedIn(key)).Id, Is.EqualTo(userId));
        Assert.That(await fixture.CountKeys(userId), Is.EqualTo(1));
        AssertStatus(await fixture.Patch(KeyPath(admin.Id!.Value), "/expiresAt", DateTime.UtcNow.AddDays(1)), HttpStatusCode.NotFound);
        await fixture.AssertNoLogin(admin.PlaintextKey);
    }

    [Test, Parallelizable]
    public async Task Redeem_AdminKeyRevivedAfterCreation_IsRefused([Values] bool postgres) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        long userId = await fixture.Feed.AddUserAsync();
        ApiKeyDetails admin = await fixture.Feed.AddKeyAsync(userId, ["admin"]);
        await SetRowExpiry(fixture, admin.Id!.Value, DateTime.UtcNow.AddHours(-1));
        EnrollmentDetails enrollment = await fixture.Enrolled(new EnrollmentParameters { UserId = userId });
        AssertStatus(await fixture.Patch(KeyPath(admin.Id!.Value), "/expiresAt", DateTime.UtcNow.AddDays(1)), HttpStatusCode.OK);
        await fixture.LoggedIn(admin.PlaintextKey);
        string key = EnrollmentFixture.NewKey();

        AssertRefused(await fixture.Redeem(enrollment.Token, key));

        Assert.That(fixture.Logged("event=enrollment.refused", "Reason"), Is.EqualTo(new object[] { "admin" }));
        await fixture.AssertNoLogin(key);
        await fixture.LoggedIn(admin.PlaintextKey);
    }

    [Test, Parallelizable]
    public async Task Redeem_TakenKeyId_IsRefusedAndTokenSurvives([Values] bool postgres) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        EnrollmentDetails enrollment = await fixture.Enrolled(NewUser("Nova"));
        string taken = EnrollmentFixture.NewKey(fixture.Feed.Key.KeyId);

        (HttpStatusCode Status, string Body) refused = await fixture.Redeem(enrollment.Token, taken);

        AssertStatus(refused, HttpStatusCode.BadRequest);
        Assert.That(ErrorText(refused), Is.EqualTo("The key id is already taken, make another key."));
        await fixture.AssertNoLogin(taken);
        await fixture.LoggedIn(fixture.Feed.Key.PlaintextKey);
        string key = EnrollmentFixture.NewKey();
        AssertStatus(await fixture.Redeem(enrollment.Token, key), HttpStatusCode.OK);
        await fixture.LoggedIn(key);
    }

    [Test, Parallelizable]
    [Description("A caller without a valid token learns nothing about which key ids exist.")]
    public async Task RedeemEnrollment_TakenKeyIdWithUnknownToken_AnswersTheSame401([Values] bool postgres) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);

        AssertRefused(await fixture.Redeem(EnrollmentFixture.NewKey(), EnrollmentFixture.NewKey(fixture.Feed.Key.KeyId)));
    }

    [Test, Parallelizable]
    public async Task Enrollment_LogsContainNoSecret([Values] bool postgres) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        EnrollmentDetails enrollment = await fixture.Enrolled(NewUser("Nova"));
        string key = EnrollmentFixture.NewKey();
        string wrong = EnrollmentFixture.NewKey(enrollment.Token[..12]);
        string malformed = EnrollmentFixture.NewKey() + "X";
        string bearer = EnrollmentFixture.NewKey();

        (HttpStatusCode Status, string Body) unreadable = await fixture.Send(HttpMethod.Post, "api/apikeys/enrollments/redemptions", bearer,
            "{\"token\":\"" + enrollment.Token + "\",\"key\":[\"" + key + "\"");
        AssertStatus(unreadable, HttpStatusCode.BadRequest);
        AssertRefused(await fixture.Redeem(wrong, key));
        AssertRefused(await fixture.Redeem(malformed, key));
        AssertStatus(await fixture.Redeem(enrollment.Token, malformed), HttpStatusCode.BadRequest);
        AssertStatus(await fixture.Redeem(enrollment.Token, EnrollmentFixture.NewKey(fixture.Feed.Key.KeyId)), HttpStatusCode.BadRequest);
        await fixture.AssertNoLogin(enrollment.Token);
        (HttpStatusCode Status, string Body) redeemed = await fixture.Redeem(enrollment.Token, key);
        AssertStatus(redeemed, HttpStatusCode.OK);
        AssertRefused(await fixture.Redeem(enrollment.Token, key));

        Assert.That(fixture.Logged("event=enrollment.created", "ApiKeyId"), Is.EqualTo(new object[] { enrollment.ApiKeyId }));
        Assert.That(fixture.Logged("event=enrollment.created", "CreatedBy"), Is.EqualTo(new object[] { (await fixture.LoggedIn(fixture.AdminKey)).Id }));
        Assert.That(fixture.Logged("event=enrollment.redeemed", "KeyId"), Is.EqualTo(new object[] { key[..12] }));
        Assert.That(fixture.Logged("event=enrollment.refused", "Reason"), Is.EqualTo(new object[] { "unknown", "malformed", "unknown" }));
        Assert.That(fixture.Log.Messages, Has.Some.Contains("Unusable request body"));

        using HMACSHA256 hmac = new(Encoding.UTF8.GetBytes(JwtAuthFixture.TestPepper));
        byte[][] fingerprints = [hmac.ComputeHash(Encoding.UTF8.GetBytes(enrollment.Token)), hmac.ComputeHash(Encoding.UTF8.GetBytes(key))];
        Assert.That((await Row(fixture, enrollment.ApiKeyId)).KeyHash, Is.EqualTo(fingerprints[1]));
        string[] secrets = [
            .. new[] { enrollment.Token, key, wrong, malformed, bearer }.Select(value => value[13..]),
            .. fingerprints.Select(Convert.ToBase64String), .. fingerprints.Select(Convert.ToHexString)
        ];
        string log = string.Join('\n', fixture.Log.Messages.Concat(fixture.Log.Entries.SelectMany(entry => entry.Fields.Values).Select(value => value?.ToString())));
        foreach (string secret in secrets) {
            Assert.That(log, Does.Not.Contain(secret).IgnoreCase);
            Assert.That(redeemed.Body + unreadable.Body, Does.Not.Contain(secret).IgnoreCase);
        }
    }

    [Test, Parallelizable]
    public async Task Enroll_WithEnrollRightForNewName_IsAllowed([Values] bool postgres, [Values("default", "read", "read,write")] string permissions) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        string caller = await fixture.AddKeyAsync(await fixture.Feed.AddUserAsync(), "enroll");
        string[]? requested = permissions == "default" ? null : permissions.Split(',');

        (HttpStatusCode Status, string Body) created = await fixture.Enroll(caller, new EnrollmentParameters { Name = "Nova", Permissions = requested });

        AssertStatus(created, HttpStatusCode.OK);
        string key = EnrollmentFixture.NewKey();
        AssertStatus(await fixture.Redeem(Json.Read<EnrollmentDetails>(created.Body).Token, key), HttpStatusCode.OK);
        UserDetails me = await fixture.LoggedIn(key);
        Assert.That(me.Name, Is.EqualTo("Nova"));
        Assert.That(me.Permissions, Is.EquivalentTo(requested ?? ["read", "write"]));
    }

    [Test, Parallelizable]
    public async Task Enroll_WithEnrollRightForExistingUser_IsRefused([Values] bool postgres) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        string caller = await fixture.AddKeyAsync(await fixture.Feed.AddUserAsync(), "enroll", "read", "write");

        AssertStatus(await fixture.Enroll(caller, new EnrollmentParameters { UserId = fixture.Feed.OwnerId }), HttpStatusCode.Forbidden);

        Assert.That(await fixture.CountKeys(fixture.Feed.OwnerId), Is.EqualTo(1));
        await fixture.LoggedIn(fixture.Feed.Key.PlaintextKey);
    }

    [TestCase("enroll", HttpStatusCode.Forbidden)]
    [TestCase("read,enroll", HttpStatusCode.Forbidden)]
    [TestCase("write", HttpStatusCode.Forbidden)]
    [TestCase("read,admin", HttpStatusCode.BadRequest)]
    [Parallelizable]
    public async Task CreateEnrollment_WithEnrollRightForOtherPermissions_IsRefused(string permissions, HttpStatusCode expected) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(false);
        string caller = await fixture.AddKeyAsync(await fixture.Feed.AddUserAsync(), "enroll");

        AssertStatus(await fixture.Enroll(caller, NewUser("Nova", permissions.Split(','))), expected);

        Assert.That(await fixture.CountUsers("Nova"), Is.Zero);
    }

    [Test, Parallelizable]
    public async Task CreateEnrollment_AdminGrantsEnroll_RedeemedKeyMayEnroll() {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(false);
        EnrollmentDetails enrollment = await fixture.Enrolled(NewUser("Nova", "read", "enroll"));
        string key = EnrollmentFixture.NewKey();
        AssertStatus(await fixture.Redeem(enrollment.Token, key), HttpStatusCode.OK);

        AssertStatus(await fixture.Enroll(key, NewUser("Vega")), HttpStatusCode.OK);
    }

    [TestCase("GET", "api/nodes")]
    [TestCase("POST", "api/nodes")]
    [TestCase("GET", "api/apikeys")]
    [TestCase("POST", "api/apikeys")]
    [TestCase("POST", "api/users")]
    [TestCase("PUT", "api/onboarding")]
    [Parallelizable]
    public async Task HandleRequirement_EnrollRightOnOtherRoutes_IsForbidden(string method, string path) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(false);
        string caller = await fixture.AddKeyAsync(await fixture.Feed.AddUserAsync(), "enroll");

        AssertStatus(await fixture.Send(new HttpMethod(method), path, caller, method == "GET" ? null : "{}"), HttpStatusCode.Forbidden);
    }

    [TestCase(false, HttpStatusCode.Unauthorized), TestCase(true, HttpStatusCode.Forbidden), Parallelizable]
    public async Task CreateEnrollment_CallerWithoutEnrollRight_IsRefused(bool loggedIn, HttpStatusCode expected) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(false);

        AssertStatus(await fixture.Enroll(loggedIn ? fixture.Feed.Key.PlaintextKey : null, NewUser("Nova")), expected);

        Assert.That(await fixture.CountUsers("Nova"), Is.Zero);
    }

    [Test, Parallelizable]
    public async Task CreateEnrollment_NameExists_IsRefusedNamingItsUserId([Values] bool postgres) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        EnrollmentDetails first = await fixture.Enrolled(NewUser("Nova"));

        (HttpStatusCode Status, string Body) second = await fixture.Enroll(fixture.AdminKey, NewUser("Nova"));

        AssertStatus(second, HttpStatusCode.BadRequest);
        Assert.That(ErrorText(second), Is.EqualTo($"A user with this name already exists, its id is {first.UserId}."));
        Assert.That(await fixture.CountUsers("Nova"), Is.EqualTo(1));
        AssertStatus(await fixture.Redeem(first.Token, EnrollmentFixture.NewKey()), HttpStatusCode.OK);
    }

    [Test, Parallelizable]
    public async Task CreateEnrollment_ConcurrentSameName_CreatesOneUser([Values] bool postgres) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);

        (HttpStatusCode Status, string Body)[] answers = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Task.Run(() => fixture.Enroll(fixture.AdminKey, NewUser("Nova")))));

        Assert.That(answers.Count(answer => answer.Status == HttpStatusCode.OK), Is.EqualTo(1));
        Assert.That(answers.Count(answer => answer.Status == HttpStatusCode.BadRequest), Is.EqualTo(5));
        Assert.That(await fixture.CountUsers("Nova"), Is.EqualTo(1));
    }

    [Test, Parallelizable]
    public async Task CreateEnrollment_SecondForSameUser_ReplacesTheOlderToken([Values] bool postgres) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        EnrollmentDetails first = await fixture.Enrolled(NewUser("Nova"));

        EnrollmentDetails second = await fixture.Enrolled(new EnrollmentParameters { UserId = first.UserId, Permissions = ["read"] });

        Assert.That(await fixture.CountKeys(first.UserId), Is.EqualTo(1));
        AssertRefused(await fixture.Redeem(first.Token, EnrollmentFixture.NewKey()));
        string key = EnrollmentFixture.NewKey();
        AssertStatus(await fixture.Redeem(second.Token, key), HttpStatusCode.OK);
        UserDetails me = await fixture.LoggedIn(key);
        Assert.That(me.Id, Is.EqualTo(first.UserId));
        Assert.That(me.Name, Is.EqualTo("Nova"));
        Assert.That(me.Permissions, Is.EquivalentTo(new[] { "read" }));
    }

    [Test, Parallelizable]
    public async Task CreateEnrollment_NewName_ListsADisabledWaitingRowFor24Hours([Values] bool postgres) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        DateTime before = DateTime.UtcNow;

        EnrollmentDetails enrollment = await fixture.Enrolled(NewUser("Nova"));

        Assert.That(enrollment.ExpiresAt.ToUniversalTime(), Is.InRange(before.AddHours(24).AddSeconds(-1), DateTime.UtcNow.AddHours(24).AddSeconds(1)));
        (HttpStatusCode Status, string Body) listed = await fixture.Send(HttpMethod.Get, "api/apikeys", fixture.AdminKey);
        AssertStatus(listed, HttpStatusCode.OK);
        ApiKeyDetails waiting = Json.Read<Page<ApiKeyDetails>>(listed.Body).Result.Single(key => key.Id == enrollment.ApiKeyId);
        Assert.Multiple(() => {
            Assert.That(waiting.Enabled, Is.False);
            Assert.That(waiting.UserId, Is.EqualTo(enrollment.UserId));
            Assert.That(waiting.EnrollmentExpiresAt, Is.Not.Null);
            Assert.That(listed.Body, Does.Not.Contain(enrollment.Token[13..]));
        });

        AssertStatus(await fixture.Redeem(enrollment.Token, EnrollmentFixture.NewKey()), HttpStatusCode.OK);
        ApiKey row = await Row(fixture, enrollment.ApiKeyId);
        Assert.That(row.Enabled, Is.True);
        Assert.That(row.EnrollmentExpiresAt, Is.Null);
    }

    [Test, Parallelizable]
    public async Task CreateEnrollment_NameDiffersOnlyInCaseOrOuterSpaces_IsRefused([Values] bool postgres, [Values("nova", "NOVA", "Nova ", " Nova")] string name) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        EnrollmentDetails first = await fixture.Enrolled(NewUser("Nova"));

        (HttpStatusCode Status, string Body) second = await fixture.Enroll(fixture.AdminKey, NewUser(name));

        AssertStatus(second, HttpStatusCode.BadRequest);
        Assert.That(ErrorText(second), Is.EqualTo($"A user with this name already exists, its id is {first.UserId}."));
    }

    [Test, Parallelizable]
    public async Task CreateEnrollment_StoredNameHasOuterSpaces_IsRefused() {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(false);
        AssertStatus(await fixture.Send(HttpMethod.Post, "api/users", fixture.AdminKey, Json.WriteString(new UserParameters { Name = "Nova " }, JsonOptions.RestApi)), HttpStatusCode.OK);
        AssertStatus(await fixture.Send(HttpMethod.Post, "api/users", fixture.AdminKey, "{}"), HttpStatusCode.OK);

        AssertStatus(await fixture.Enroll(fixture.AdminKey, NewUser("Nova")), HttpStatusCode.BadRequest);
        AssertStatus(await fixture.Enroll(fixture.AdminKey, NewUser("Nova 2")), HttpStatusCode.OK);
    }

    [Test, Parallelizable]
    public async Task CreateEnrollment_NameWithOuterSpaces_StoresItTrimmed() {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(false);

        Assert.That((await fixture.Enrolled(NewUser(" Nova "))).Name, Is.EqualTo("Nova"));

        Assert.That(await fixture.CountUsers("Nova"), Is.EqualTo(1));
    }

    [Test, Parallelizable]
    public async Task CreateEnrollment_AuthenticationDisabled_IsOpenButNeverGrantsAdmin() {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(false, authEnabled: false);

        (HttpStatusCode Status, string Body) created = await fixture.Enroll(null, NewUser("Nova"));
        AssertStatus(created, HttpStatusCode.OK);
        (HttpStatusCode Status, string Body) replaced = await fixture.Enroll(null, new EnrollmentParameters { UserId = Json.Read<EnrollmentDetails>(created.Body).UserId });
        AssertStatus(replaced, HttpStatusCode.OK);
        AssertStatus(await fixture.Enroll(null, NewUser("Vega", "admin")), HttpStatusCode.BadRequest);
        EnrollmentDetails enrollment = Json.Read<EnrollmentDetails>(replaced.Body);
        AssertStatus(await fixture.Redeem(enrollment.Token, EnrollmentFixture.NewKey()), HttpStatusCode.OK);

        Assert.That((await Row(fixture, enrollment.ApiKeyId)).Enabled, Is.True);
        Assert.That(fixture.Logged("event=enrollment.created", "CreatedBy"), Is.EqualTo(new object?[] { null, null }));
    }

    [Test, Parallelizable]
    public async Task ListApiKeys_AllFieldsRequested_ReturnsEnrollmentExpiry() {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(false);
        EnrollmentDetails enrollment = await fixture.Enrolled(NewUser("Nova"));

        Page<ApiKeyDetails> page = await fixture.Feed.HttpService().Get<Page<ApiKeyDetails>>(
            Rest.PathQuery(new QueryParameters("fields", "id,keyid,permissions,user.id,enabled,createdat,lastusedat,expiresat,enrollmentexpiresat"), TestSetup.BaseUrl, "api", "apikeys"),
            new HttpOptions { TokenProvider = new NodeChangeTokenProvider(fixture.AdminKey) });

        ApiKeyDetails waiting = page.Result.Single(key => key.Id == enrollment.ApiKeyId);
        Assert.That(waiting.EnrollmentExpiresAt, Is.Not.Null);
        Assert.That(page.Result.Where(key => key.Id != waiting.Id).Select(key => key.EnrollmentExpiresAt), Is.Not.Empty.And.All.Null);
    }

    [TestCase(null, null, null, HttpStatusCode.BadRequest, TestName = "CreateEnrollment_NeitherNameNorUser_IsRefused")]
    [TestCase(" ", null, null, HttpStatusCode.BadRequest, TestName = "CreateEnrollment_BlankName_IsRefused")]
    [TestCase("Nova", 1L, null, HttpStatusCode.BadRequest, TestName = "CreateEnrollment_NameAndUser_IsRefused")]
    [TestCase("Nova", null, "root", HttpStatusCode.BadRequest, TestName = "CreateEnrollment_UnknownPermission_IsRefused")]
    [TestCase(null, 4711L, null, HttpStatusCode.NotFound, TestName = "CreateEnrollment_UnknownUser_IsNotFound")]
    [Parallelizable]
    public async Task CreateEnrollment_UnusableParameters_IsRefused(string? name, long? userId, string? permission, HttpStatusCode expected) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(false);

        AssertStatus(await fixture.Enroll(fixture.AdminKey, new EnrollmentParameters { Name = name, UserId = userId, Permissions = permission == null ? null : [permission] }), expected);

        Assert.That(await fixture.Database.Load<ApiKey>(DB.Count()).Where(k => k.EnrollmentExpiresAt != null).ExecuteScalarAsync<long>(), Is.Zero);
    }

    [Test, Parallelizable]
    public async Task RedeemEnrollment_UnusableToken_AnswersTheSame401AndLogsTheReason(
        [Values] bool postgres,
        [Values("missing", "malformed", "unknown", "wrong-secret", "ordinary-key", "expired", "expired-row", "withdrawn", "disabled-user", "deleted-user")] string state) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        EnrollmentDetails enrollment = await fixture.Enrolled(NewUser("Nova"));
        string? token = enrollment.Token;
        string reason = "unknown";
        switch (state) {
            case "missing":
                token = null;
                reason = "malformed";
                break;
            case "malformed":
                token = "not a token";
                reason = "malformed";
                break;
            case "unknown":
                token = EnrollmentFixture.NewKey();
                break;
            case "wrong-secret":
                token = EnrollmentFixture.NewKey(enrollment.Token[..12]);
                break;
            case "ordinary-key":
                token = fixture.Feed.Key.PlaintextKey;
                reason = "not_an_enrollment";
                break;
            case "expired":
                await ExpireEnrollment(fixture, enrollment.ApiKeyId);
                reason = "expired";
                break;
            case "expired-row":
                await SetRowExpiry(fixture, enrollment.ApiKeyId, DateTime.UtcNow.AddMinutes(-1));
                reason = "key_expired";
                break;
            case "withdrawn":
                AssertStatus(await fixture.Send(HttpMethod.Delete, KeyPath(enrollment.ApiKeyId), fixture.AdminKey), HttpStatusCode.OK);
                break;
            case "disabled-user":
                AssertStatus(await fixture.Patch(UserPath(enrollment.UserId), "/enabled", false), HttpStatusCode.OK);
                reason = "disabled_user";
                break;
            case "deleted-user":
                AssertStatus(await fixture.Send(HttpMethod.Delete, UserPath(enrollment.UserId), fixture.AdminKey), HttpStatusCode.OK);
                reason = "disabled_user";
                break;
        }
        string key = EnrollmentFixture.NewKey();

        AssertRefused(await fixture.Redeem(token, key));

        Assert.That(fixture.Logged("event=enrollment.refused", "Reason"), Is.EqualTo(new object[] { reason }));
        await fixture.AssertNoLogin(key);
        await fixture.LoggedIn(fixture.Feed.Key.PlaintextKey);
    }

    [TestCase(null), TestCase(""), TestCase("ABCDEFGHIJKL"), TestCase("abcdefghijkl.ABCDEFGHIJKLMNOPQRSTUVWX"), TestCase("ABCDEFGHIJKL.ABCDEFGHIJKLMNOPQRSTUVW")]
    [TestCase("ABCDEFGHIJKL.ABCDEFGHIJKLMNOPQRSTUVWX\n"), TestCase("ABCDEFGHIJK.ABCDEFGHIJKLMNOPQRSTUVWXY"), Parallelizable]
    public async Task RedeemEnrollment_KeyInWrongFormat_IsRefusedAndTokenSurvives(string? key) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(false);
        EnrollmentDetails enrollment = await fixture.Enrolled(NewUser("Nova"));

        (HttpStatusCode Status, string Body) refused = await fixture.Redeem(enrollment.Token, key);

        AssertStatus(refused, HttpStatusCode.BadRequest);
        Assert.That(ErrorText(refused), Does.StartWith("The key must hold 12 characters"));
        AssertStatus(await fixture.Redeem(enrollment.Token, EnrollmentFixture.NewKey()), HttpStatusCode.OK);
    }

    [Test, Parallelizable]
    public async Task RedeemEnrollment_ValidToken_AnswersOnlyUserNameAndPermissions() {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(false);
        EnrollmentDetails enrollment = await fixture.Enrolled(NewUser("Nova", "read"));

        (HttpStatusCode Status, string Body) answer = await fixture.Redeem(enrollment.Token, EnrollmentFixture.NewKey());

        AssertStatus(answer, HttpStatusCode.OK);
        Assert.That(Json.Read<Dictionary<string, object>>(answer.Body).Keys, Is.EquivalentTo(new[] { "userId", "name", "permissions" }));
        RedemptionDetails details = Json.Read<RedemptionDetails>(answer.Body);
        Assert.That(details.UserId, Is.EqualTo(enrollment.UserId));
        Assert.That(details.Name, Is.EqualTo("Nova"));
        Assert.That(details.Permissions, Is.EqualTo(new[] { "read" }));
    }

    [Test, Parallelizable]
    public async Task RedeemEnrollment_RowExpiresLater_KeyWorksUntilThen([Values] bool postgres) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        EnrollmentDetails enrollment = await fixture.Enrolled(NewUser("Nova"));
        await SetRowExpiry(fixture, enrollment.ApiKeyId, DateTime.UtcNow.AddHours(1));
        string key = EnrollmentFixture.NewKey();

        AssertStatus(await fixture.Redeem(enrollment.Token, key), HttpStatusCode.OK);

        await fixture.LoggedIn(key);
        Assert.That((await Row(fixture, enrollment.ApiKeyId)).ExpiresAt, Is.Not.Null);
    }

    [Test, Parallelizable]
    public async Task RedeemEnrollment_RowExpired_KeepsTokenAndOldKeys([Values] bool postgres) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        EnrollmentDetails enrollment = await fixture.Enrolled(new EnrollmentParameters { UserId = fixture.Feed.OwnerId });
        await SetRowExpiry(fixture, enrollment.ApiKeyId, DateTime.UtcNow.AddMinutes(-1));

        AssertRefused(await fixture.Redeem(enrollment.Token, EnrollmentFixture.NewKey()));

        await fixture.LoggedIn(fixture.Feed.Key.PlaintextKey);
        await SetRowExpiry(fixture, enrollment.ApiKeyId, DateTime.UtcNow.AddHours(1));
        AssertStatus(await fixture.Redeem(enrollment.Token, EnrollmentFixture.NewKey()), HttpStatusCode.OK);
    }

    [Test, Parallelizable]
    [Description("An unusable token is refused while the provisioning lock is held elsewhere, so it cannot queue for it; a valid one waits.")]
    public async Task RedeemEnrollment_ProvisioningLockHeld_OnlyValidTokenWaits() {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(true);
        EnrollmentDetails valid = await fixture.Enrolled(NewUser("Nova"));
        EnrollmentDetails expired = await fixture.Enrolled(NewUser("Vega"));
        EnrollmentDetails disabled = await fixture.Enrolled(NewUser("Lyra"));
        await ExpireEnrollment(fixture, expired.ApiKeyId);
        AssertStatus(await fixture.Patch(UserPath(disabled.UserId), "/enabled", false), HttpStatusCode.OK);
        string[] unusable = [EnrollmentFixture.NewKey(), EnrollmentFixture.NewKey(valid.Token[..12]), fixture.Feed.Key.PlaintextKey, expired.Token, disabled.Token];
        Task<(HttpStatusCode Status, string Body)> waiting;

        using (Transaction holder = fixture.Database.Transaction()) {
            waiting = await RedeemBehindLock(fixture, holder, valid.Token, EnrollmentFixture.NewKey());
            foreach (string token in unusable)
                AssertRefused(await fixture.Redeem(token, EnrollmentFixture.NewKey()).WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.That(waiting.IsCompleted, Is.False);
        }

        AssertStatus(await waiting.WaitAsync(TimeSpan.FromSeconds(10)), HttpStatusCode.OK);
    }

    [Test, Parallelizable]
    [Description("A redemption waiting for the provisioning lock decides on the data as it is once it holds the lock.")]
    public async Task RedeemEnrollment_ChangedWhileWaitingForLock_IsRefused([Values("disabled-user", "deleted-user", "account-admin", "admin-key", "expired")] string change) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(true);
        EnrollmentDetails enrollment = await fixture.Enrolled(NewUser("Nova"));
        string key = EnrollmentFixture.NewKey();
        string reason = "admin";
        Task<(HttpStatusCode Status, string Body)> waiting;

        using (Transaction holder = fixture.Database.Transaction()) {
            waiting = await RedeemBehindLock(fixture, holder, enrollment.Token, key);
            switch (change) {
                case "disabled-user":
                    AssertStatus(await fixture.Patch(UserPath(enrollment.UserId), "/enabled", false), HttpStatusCode.OK);
                    reason = "disabled_user";
                    break;
                case "deleted-user":
                    AssertStatus(await fixture.Send(HttpMethod.Delete, UserPath(enrollment.UserId), fixture.AdminKey), HttpStatusCode.OK);
                    reason = "disabled_user";
                    break;
                case "account-admin":
                    AssertStatus(await fixture.Patch(UserPath(enrollment.UserId), "/permissions", new[] { "admin" }), HttpStatusCode.OK);
                    break;
                case "admin-key":
                    await fixture.AddKeyAsync(enrollment.UserId, "admin");
                    break;
                case "expired":
                    await ExpireEnrollment(fixture, enrollment.ApiKeyId);
                    reason = "expired";
                    break;
            }
            Assert.That(waiting.IsCompleted, Is.False);
        }

        AssertRefused(await waiting.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.That(fixture.Logged("event=enrollment.refused", "Reason"), Is.EqualTo(new object[] { reason }));
        await fixture.AssertNoLogin(key);
        Assert.That((await Row(fixture, enrollment.ApiKeyId)).Enabled, Is.False);
    }

    [Test, Parallelizable]
    [Description("Two valid tokens redeemed at once with keys sharing a key id never both succeed.")]
    public async Task RedeemEnrollment_ConcurrentKeysShareKeyId_SecondIsRefused() {
        using EmbeddingPostgresDatabase postgres = await StartPostgres();
        using JwtAuthFixture direct = new(postgres.Entities);
        using JwtAuthFixture held = new(new EntityManager(UpdateGateClient.Wrap(postgres.Entities.DBClient, out UpdateGateClient gate)));
        IApiKeyService keys = direct.Services.GetRequiredService<IApiKeyService>();
        EnrollmentDetails nova = await keys.CreateEnrollment(NewUser("Nova"), null, true);
        EnrollmentDetails vega = await keys.CreateEnrollment(NewUser("Vega"), null, true);
        string novaKey = EnrollmentFixture.NewKey();
        string keyId = novaKey[..12];
        gate.Arm();

        Task<RedemptionDetails> first = held.Services.GetRequiredService<IApiKeyService>().RedeemEnrollment(new RedemptionParameters { Token = nova.Token, Key = novaKey });
        await gate.UpdateStarted.WaitAsync(TimeSpan.FromSeconds(10));
        Task<RedemptionDetails> second = keys.RedeemEnrollment(new RedemptionParameters { Token = vega.Token, Key = EnrollmentFixture.NewKey(keyId) });
        await LockWaiterOrCompletion(postgres.Scalar<long>, second);
        gate.Release();

        Assert.That((await first).UserId, Is.EqualTo(nova.UserId));
        Assert.ThrowsAsync<ArgumentException>(() => second);
        Assert.That(await postgres.Entities.Load<ApiKey>(DB.Count()).Where(k => k.KeyId == keyId).ExecuteScalarAsync<long>(), Is.EqualTo(1));
    }

    [TestCase("admin"), TestCase("withdraw"), TestCase("user"), TestCase("expire"), Parallelizable]
    [Description("A change of the waiting row committed after the checks but before the write still refuses the token.")]
    public async Task RedeemEnrollment_RowChangedDuringRedemption_IsRefused(string change) {
        using EmbeddingPostgresDatabase postgres = await StartPostgres();
        using JwtAuthFixture direct = new(postgres.Entities);
        using JwtAuthFixture held = new(new EntityManager(UpdateGateClient.Wrap(postgres.Entities.DBClient, out UpdateGateClient gate)));
        IApiKeyService keys = direct.Services.GetRequiredService<IApiKeyService>();
        EnrollmentDetails enrollment = await keys.CreateEnrollment(NewUser("Nova"), null, true);
        ApiKeyDetails admin = await keys.CreateUserWithKey("root", null, ["admin"]);
        gate.Arm();

        Task<RedemptionDetails> redemption = held.Services.GetRequiredService<IApiKeyService>()
            .RedeemEnrollment(new RedemptionParameters { Token = enrollment.Token, Key = EnrollmentFixture.NewKey() });
        await gate.UpdateStarted.WaitAsync(TimeSpan.FromSeconds(10));
        switch (change) {
            case "admin": await keys.UpdateApiKey(enrollment.ApiKeyId, null, Replace("/permissions", new object[] { "admin" })); break;
            case "withdraw": await keys.DeleteApiKey(enrollment.ApiKeyId); break;
            case "user": await keys.UpdateApiKey(enrollment.ApiKeyId, null, Replace("/userId", admin.UserId!.Value)); break;
            case "expire": await keys.UpdateApiKey(enrollment.ApiKeyId, null, Replace("/expiresAt", DateTime.UtcNow.AddMinutes(-1))); break;
        }
        gate.Release();

        Assert.ThrowsAsync<AuthenticationFailedException>(() => redemption);
        ApiKey working = await postgres.Entities.Load<ApiKey>().Where(k => k.Enabled).ExecuteEntityAsync();
        Assert.That(working.Id, Is.EqualTo(admin.Id));
        Assert.That(await postgres.Entities.Load<ApiKey>(DB.Count()).Where(k => k.Enabled).ExecuteScalarAsync<long>(), Is.EqualTo(1));
    }

    static PatchOperation Replace(string path, object value) => new() { Op = "replace", Path = path, Value = value };

    static async Task<EmbeddingPostgresDatabase> StartPostgres() {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("POSTGRES_CONNECTION")))
            Assert.Ignore("POSTGRES_CONNECTION is required");
        EmbeddingPostgresDatabase postgres = new();
        await postgres.Start();
        return postgres;
    }

    static async Task<Task<(HttpStatusCode Status, string Body)>> RedeemBehindLock(EnrollmentFixture fixture, Transaction holder, string token, string key) {
        await fixture.Database.DBClient.NonQueryAsync(holder, "SELECT pg_advisory_xact_lock(1145656911,34331)");
        Task<(HttpStatusCode Status, string Body)> waiting = Task.Run(() => fixture.Redeem(token, key));
        await LockWaiterOrCompletion(fixture.Feed.PostgresScalar<long>, waiting);
        Assert.That(waiting.IsCompleted, Is.False);
        return waiting;
    }

    static async Task LockWaiterOrCompletion(Func<string, (string Name, object Value)[], long> scalar, Task redemption) {
        const string Waiters = "SELECT count(*) FROM pg_locks WHERE locktype='advisory' AND NOT granted AND database=(SELECT oid FROM pg_database WHERE datname=current_database())";
        DateTime deadline = DateTime.UtcNow.AddSeconds(10);
        while (!redemption.IsCompleted && scalar(Waiters, []) == 0) {
            Assert.That(DateTime.UtcNow, Is.LessThan(deadline), "the redemption neither waited for the lock nor completed");
            await Task.Delay(20);
        }
    }
}
