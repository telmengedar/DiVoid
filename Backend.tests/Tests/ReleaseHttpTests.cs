using System.Net;
using Backend.Errors.Exceptions;
using Backend.Models.Auth;
using Backend.tests.Fixtures;
using Pooshit.AspNetCore.Services.Errors;
using Pooshit.Http.Paths;
using Pooshit.Json;

namespace Backend.tests.Tests;

/// <summary>Checks who may release the exchange of which api key, over HTTP.</summary>
[TestFixture, Parallelizable]
public class ReleaseHttpTests {
    const string OtherRight = "Only a key whose permissions are among read, write and enroll can be exchanged.";
    const string AdminUser = "No key of a user holding admin permission on the account or on any key which has not ended, disabled ones included, can be exchanged.";

    static void AssertStatus((HttpStatusCode Status, string Body) answer, HttpStatusCode expected) =>
        Assert.That(answer.Status, Is.EqualTo(expected), answer.Body);

    static string ErrorText((HttpStatusCode Status, string Body) answer) => Json.Read<ErrorResponse>(answer.Body).Text;

    static string KeyPath(long apiKeyId) => Rest.Path("api", "apikeys", apiKeyId.ToString());

    static async Task<string> KeyIdOfRow(EnrollmentFixture fixture, long apiKeyId) =>
        (await fixture.Database.Load<ApiKey>().Where(k => k.Id == apiKeyId).ExecuteEntityAsync()).KeyId;

    static async Task<string> Holder(EnrollmentFixture fixture) =>
        await fixture.AddKeyAsync(await fixture.Feed.AddUserAsync(), "read", "enroll");

    [Test, Parallelizable]
    public async Task Release_ByAdmin_IsAllowed([Values] bool postgres) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        ApiKeyDetails target = fixture.Feed.Key;

        (HttpStatusCode Status, string Body) answer = await fixture.Release(fixture.AdminKey, target.KeyId);

        AssertStatus(answer, HttpStatusCode.OK);
        ReleaseDetails details = Json.Read<ReleaseDetails>(answer.Body);
        Assert.That(details.KeyId, Is.EqualTo(target.KeyId));
        Assert.That(details.UserId, Is.EqualTo(fixture.Feed.OwnerId));
        Assert.That(details.Name, Is.EqualTo("fixture-user"));
        Assert.That(details.Permissions, Is.EquivalentTo(new[] { "read", "write" }));
        Assert.That(details.ExpiresAt.ToUniversalTime(), Is.EqualTo(DateTime.UtcNow.AddMinutes(15)).Within(TimeSpan.FromSeconds(30)));
        Assert.That(details.Release, Is.Not.Empty.And.Not.Contains("."));
        Assert.That(answer.Body, Does.Not.Contain(target.PlaintextKey[13..]));
        Assert.That(await KeyIdOfRow(fixture, target.Id!.Value), Is.EqualTo(target.KeyId));
    }

    [Test, Parallelizable]
    public async Task Release_WithEnrollRight_AllowsTheExchange([Values] bool postgres) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        string holder = await Holder(fixture);
        string key = EnrollmentFixture.NewKey();

        (HttpStatusCode Status, string Body) answer = await fixture.Release(holder, fixture.Feed.Key.KeyId);

        AssertStatus(answer, HttpStatusCode.OK);
        AssertStatus(await fixture.Exchange(fixture.Feed.Key.PlaintextKey, key, Json.Read<ReleaseDetails>(answer.Body).Release), HttpStatusCode.OK);
        await fixture.LoggedIn(key);
    }

    [Test, Parallelizable]
    public async Task Release_WithoutEnroll_IsRefused([Values] bool postgres) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        string caller = await fixture.AddKeyAsync(await fixture.Feed.AddUserAsync(), "read", "write");

        (HttpStatusCode Status, string Body) answer = await fixture.Release(caller, fixture.Feed.Key.KeyId);

        AssertStatus(answer, HttpStatusCode.Forbidden);
        Assert.That(ErrorText(answer), Is.EqualTo("Caller lacks required permission 'enroll'"));
        AssertStatus(await fixture.Release(null, fixture.Feed.Key.KeyId), HttpStatusCode.Unauthorized);
        Assert.That(fixture.Logged("event=apikey.released", "KeyId"), Is.Empty);
    }

    [Test, Parallelizable]
    public async Task Release_ForKeyOfOwnUser_IsRefused(
        [Values] bool postgres,
        [Values("itself", "other_home")] string source) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        ApiKeyDetails holder = await fixture.Feed.AddKeyAsync(fixture.Feed.OwnerId, ["read", "write", "enroll"]);
        string target = source == "itself" ? holder.KeyId : fixture.Feed.Key.KeyId;

        (HttpStatusCode Status, string Body) answer = await fixture.Release(holder.PlaintextKey, target);

        AssertStatus(answer, HttpStatusCode.Forbidden);
        Assert.That(ErrorText(answer), Is.EqualTo("A key of your own user cannot be released by you."));
        AssertStatus(await fixture.Release(fixture.AdminKey, target), HttpStatusCode.OK);
    }

    [Test, Parallelizable]
    public async Task Release_AloneIsNoLogin([Values] bool postgres) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        string holder = await Holder(fixture);
        string release = await fixture.ReleaseFor(fixture.Feed.Key.PlaintextKey);
        string key = EnrollmentFixture.NewKey();

        await fixture.AssertNoLogin(release);
        AssertStatus(await fixture.Exchange(null, key, release), HttpStatusCode.Unauthorized);
        AssertStatus(await fixture.Exchange(release, key, release), HttpStatusCode.Unauthorized);
        AssertStatus(await fixture.Exchange(holder, key, release), HttpStatusCode.Forbidden);

        await fixture.AssertNoLogin(key);
        await fixture.LoggedIn(fixture.Feed.Key.PlaintextKey);
        await fixture.LoggedIn(holder);
    }

    [Test, Parallelizable]
    public async Task Release_UnknownKeyId_IsNotFound([Values] bool postgres) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);

        string keyId = EnrollmentFixture.NewKey()[..12];

        (HttpStatusCode Status, string Body) answer = await fixture.Release(fixture.AdminKey, keyId);

        AssertStatus(answer, HttpStatusCode.NotFound);
        Assert.That(ErrorText(answer), Does.Contain(keyId));
    }

    [Test, Parallelizable]
    public async Task Release_AddressWithAFullKey_IsNotFoundWithoutRepeatingIt([Values("full_key", "shorter", "longer")] string source) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(false);
        string full = fixture.Feed.Key.PlaintextKey;
        string address = source switch {
            "shorter" => full[..11],
            "longer" => full[..12] + "A",
            _ => full
        };
        AssertStatus(await fixture.Release(fixture.AdminKey, full[..12]), HttpStatusCode.OK);

        (HttpStatusCode Status, string Body) answer = await fixture.Release(fixture.AdminKey, address);

        AssertStatus(answer, HttpStatusCode.NotFound);
        Assert.That(answer.Body, Is.Empty);
        Assert.That(string.Join('\n', fixture.Log.Messages), Does.Not.Contain(full[13..]));
        Assert.That(fixture.Logged("event=apikey.released", "KeyId"), Has.Length.EqualTo(1));
    }

    [Test, Parallelizable]
    public async Task Release_ForKeyWhichCannotLogIn_IsRefused(
        [Values] bool postgres,
        [Values("key", "expired", "user", "enrollment")] string source) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        ApiKeyDetails target = fixture.Feed.Key;
        string keyId = target.KeyId;
        switch (source) {
            case "key":
                AssertStatus(await fixture.Patch(KeyPath(target.Id!.Value), "/enabled", false), HttpStatusCode.OK);
                break;
            case "expired":
                AssertStatus(await fixture.Patch(KeyPath(target.Id!.Value), "/expiresAt", DateTime.UtcNow.AddDays(-1)), HttpStatusCode.OK);
                break;
            case "user":
                AssertStatus(await fixture.Patch(Rest.Path("api", "users", fixture.Feed.OwnerId.ToString()), "/enabled", false), HttpStatusCode.OK);
                break;
            default:
                keyId = (await fixture.Enrolled(new EnrollmentParameters { UserId = fixture.Feed.OwnerId })).Token[..12];
                break;
        }

        (HttpStatusCode Status, string Body) answer = await fixture.Release(fixture.AdminKey, keyId);

        AssertStatus(answer, HttpStatusCode.BadRequest);
        Assert.That(ErrorText(answer), Is.EqualTo("A disabled or expired key, or a key of a disabled user, cannot be exchanged."));
    }

    [Test, Parallelizable]
    public async Task Release_AndExchange_AdminOnAccountOrAnyKey_IsRefused(
        [Values] bool postgres,
        [Values("account", "same_key", "other_key", "disabled_key", "ending_key")] string source) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        ApiKeyDetails target = fixture.Feed.Key;
        string release = await fixture.ReleaseFor(target.PlaintextKey);
        switch (source) {
            case "account":
                AssertStatus(await fixture.Patch(Rest.Path("api", "users", fixture.Feed.OwnerId.ToString()), "/permissions", new[] { "admin" }), HttpStatusCode.OK);
                break;
            case "same_key":
                AssertStatus(await fixture.Patch(KeyPath(target.Id!.Value), "/permissions", new[] { "read", "admin" }), HttpStatusCode.OK);
                break;
            case "other_key":
                await fixture.AddKeyAsync(fixture.Feed.OwnerId, "admin");
                break;
            case "ending_key":
                ApiKeyDetails ending = await fixture.Feed.AddKeyAsync(fixture.Feed.OwnerId, ["admin"]);
                AssertStatus(await fixture.Patch(KeyPath(ending.Id!.Value), "/expiresAt", DateTime.UtcNow.AddDays(1)), HttpStatusCode.OK);
                break;
            default:
                ApiKeyDetails disabled = await fixture.Feed.AddKeyAsync(fixture.Feed.OwnerId, ["admin"]);
                AssertStatus(await fixture.Patch(KeyPath(disabled.Id!.Value), "/enabled", false), HttpStatusCode.OK);
                break;
        }
        string key = EnrollmentFixture.NewKey();

        (HttpStatusCode Status, string Body) released = await fixture.Release(fixture.AdminKey, target.KeyId);
        (HttpStatusCode Status, string Body) exchanged = await fixture.Exchange(target.PlaintextKey, key, release);

        string expected = source == "same_key" ? OtherRight : AdminUser;
        AssertStatus(released, HttpStatusCode.BadRequest);
        Assert.That(ErrorText(released), Is.EqualTo(expected));
        AssertStatus(exchanged, HttpStatusCode.Forbidden);
        Assert.That(ErrorText(exchanged), Is.EqualTo(expected));
        await fixture.LoggedIn(target.PlaintextKey);
        await fixture.AssertNoLogin(key);
    }

    [Test, Parallelizable]
    public async Task Release_AndExchange_UserWithEndedAdminKey_IsAllowed([Values] bool postgres) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        ApiKeyDetails target = fixture.Feed.Key;
        ApiKeyDetails admin = await fixture.Feed.AddKeyAsync(fixture.Feed.OwnerId, ["admin"]);
        AssertStatus(await fixture.Patch(KeyPath(admin.Id!.Value), "/expiresAt", DateTime.UtcNow.AddDays(-1)), HttpStatusCode.OK);
        await fixture.AssertNoLogin(admin.PlaintextKey);
        string key = EnrollmentFixture.NewKey();

        AssertStatus(await fixture.Exchange(target.PlaintextKey, key, await fixture.ReleaseFor(target.PlaintextKey)), HttpStatusCode.OK);

        await fixture.LoggedIn(key);
        AssertStatus(await fixture.Patch(KeyPath(admin.Id!.Value), "/expiresAt", DateTime.UtcNow.AddDays(1)), HttpStatusCode.OK);
        await fixture.LoggedIn(admin.PlaintextKey);
        AssertStatus(await fixture.Send(HttpMethod.Get, "api/apikeys", key), HttpStatusCode.Forbidden);
    }

    [Test, Parallelizable]
    public async Task Exchange_AdminKeyRevivedAfterRelease_IsRefused([Values] bool postgres) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        ApiKeyDetails target = fixture.Feed.Key;
        ApiKeyDetails admin = await fixture.Feed.AddKeyAsync(fixture.Feed.OwnerId, ["admin"]);
        AssertStatus(await fixture.Patch(KeyPath(admin.Id!.Value), "/expiresAt", DateTime.UtcNow.AddDays(-1)), HttpStatusCode.OK);
        string release = await fixture.ReleaseFor(target.PlaintextKey);
        AssertStatus(await fixture.Patch(KeyPath(admin.Id!.Value), "/expiresAt", DateTime.UtcNow.AddDays(1)), HttpStatusCode.OK);
        await fixture.LoggedIn(admin.PlaintextKey);
        string key = EnrollmentFixture.NewKey();

        (HttpStatusCode Status, string Body) exchanged = await fixture.Exchange(target.PlaintextKey, key, release);

        AssertStatus(exchanged, HttpStatusCode.Forbidden);
        Assert.That(ErrorText(exchanged), Is.EqualTo(AdminUser));
        await fixture.LoggedIn(target.PlaintextKey);
        await fixture.AssertNoLogin(key);
    }

    [Test, Parallelizable]
    public async Task Release_AndExchange_KeyWithOtherRight_IsRefused(
        [Values] bool postgres,
        [Values("alert", "read,alert", "raed", "read,raed", "")] string permissions) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        ApiKeyDetails target = fixture.Feed.Key;
        string release = await fixture.ReleaseFor(target.PlaintextKey);
        string[] granted = permissions.Split(',', StringSplitOptions.RemoveEmptyEntries);
        (HttpStatusCode Status, string Body) patched = await fixture.Patch(KeyPath(target.Id!.Value), "/permissions", granted);
        AssertStatus(patched, HttpStatusCode.OK);
        Assert.That(Json.Read<ApiKeyDetails>(patched.Body).Permissions, Is.EquivalentTo(granted));
        string key = EnrollmentFixture.NewKey();

        (HttpStatusCode Status, string Body) released = await fixture.Release(fixture.AdminKey, target.KeyId);
        (HttpStatusCode Status, string Body) exchanged = await fixture.Exchange(target.PlaintextKey, key, release);
        AuthorizationFailedException refused = Assert.ThrowsAsync<AuthorizationFailedException>(() =>
            fixture.Feed.Keys.ExchangeKey(target.Id!.Value, target.KeyId, new ExchangeParameters { Key = key, Release = release }))!;

        AssertStatus(released, HttpStatusCode.BadRequest);
        Assert.That(ErrorText(released), Is.EqualTo(OtherRight));
        AssertStatus(exchanged, HttpStatusCode.Forbidden);
        Assert.That(refused.Message, Is.EqualTo(OtherRight));
        Assert.That(await KeyIdOfRow(fixture, target.Id!.Value), Is.EqualTo(target.KeyId));
        await fixture.AssertNoLogin(key);
    }
}
