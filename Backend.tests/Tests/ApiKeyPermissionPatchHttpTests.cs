using System.Net;
using Backend.Models.Auth;
using Backend.tests.Fixtures;
using Pooshit.AspNetCore.Services.Errors;
using Pooshit.AspNetCore.Services.Patches;
using Pooshit.Http.Paths;
using Pooshit.Json;

namespace Backend.tests.Tests;

/// <summary>Checks which permissions a key can be patched to.</summary>
[TestFixture, Parallelizable]
public sealed class ApiKeyPermissionPatchHttpTests {

    static string KeyPath(ApiKeyDetails key) => Rest.Path("api", "apikeys", key.Id!.Value.ToString());

    static Task<ApiKey> Stored(EnrollmentFixture fixture, ApiKeyDetails key) =>
        fixture.Database.Load<ApiKey>().Where(row => row.Id == key.Id).ExecuteEntityAsync();

    static Task<(HttpStatusCode Status, string Body)> Patch(EnrollmentFixture fixture, ApiKeyDetails key, params PatchOperation[] patches) =>
        fixture.Send(HttpMethod.Patch, KeyPath(key), fixture.AdminKey, Json.WriteString(patches, JsonOptions.RestApi));

    static PatchOperation Replace(string path, object? value) => new() { Op = "replace", Path = path, Value = value };

    [Test, Parallelizable]
    public async Task UpdateApiKey_PermissionsCreateRefuses_Returns400AndKeepsKey(
        [Values] bool postgres,
        [Values("raed", "read,raed", "Read", "alert,read", "admin,alert", "alert,alert")] string permissions) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        ApiKeyDetails key = await fixture.Feed.AddKeyAsync(await fixture.Feed.AddUserAsync(), ["read"]);
        string[] granted = permissions.Split(',');
        ArgumentException refused = Assert.ThrowsAsync<ArgumentException>(() => fixture.Feed.AddKeyAsync(fixture.Feed.OwnerId, granted))!;

        (HttpStatusCode status, string body) = await Patch(fixture, key, Replace("/enabled", false), Replace("/permissions", granted));

        Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), body);
        Assert.That(Json.Read<ErrorResponse>(body).Text, Is.EqualTo(refused.Message));
        ApiKey stored = await Stored(fixture, key);
        Assert.That(stored.Permissions, Is.EqualTo("[\"read\"]"));
        Assert.That(stored.Enabled, Is.True);
    }

    [Test, Parallelizable]
    public async Task UpdateApiKey_RefusedPermissionsBeforeAnotherOperation_Returns400AndKeepsKey([Values] bool postgres) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        ApiKeyDetails key = await fixture.Feed.AddKeyAsync(await fixture.Feed.AddUserAsync(), ["read"]);

        (HttpStatusCode status, string body) = await Patch(fixture, key, Replace("/permissions", new[] { "raed" }), Replace("/enabled", false));

        Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), body);
        ApiKey stored = await Stored(fixture, key);
        Assert.That(stored.Permissions, Is.EqualTo("[\"read\"]"));
        Assert.That(stored.Enabled, Is.True);
    }

    [Test, Parallelizable]
    public async Task UpdateApiKey_StoredUnknownWordSentAgain_Returns400([Values] bool postgres) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        ApiKeyDetails key = await fixture.Feed.AddKeyAsync(await fixture.Feed.AddUserAsync(), ["read"]);
        await fixture.Database.Update<ApiKey>().Set(row => row.Permissions == "[\"raed\"]").Where(row => row.Id == key.Id).ExecuteAsync();

        (HttpStatusCode status, string body) = await Patch(fixture, key, Replace("/permissions", new[] { "raed" }));

        Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), body);
    }

    [Test, Parallelizable]
    public async Task UpdateApiKey_PermissionsCleared_Returns400AndKeepsKey([Values] bool postgres, [Values("/permissions", "/PERMISSIONS")] string path) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        ApiKeyDetails key = await fixture.Feed.AddKeyAsync(await fixture.Feed.AddUserAsync(), ["read"]);

        (HttpStatusCode status, string body) = await Patch(fixture, key, Replace(path, null));

        Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), body);
        Assert.That(Json.Read<ErrorResponse>(body).Text, Does.StartWith("Permissions must be a non-empty array."));
        Assert.That((await Stored(fixture, key)).Permissions, Is.EqualTo("[\"read\"]"));
    }

    [Test, Parallelizable]
    public async Task UpdateApiKey_PermissionsEmptied_StripsAllRights([Values] bool postgres) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        ApiKeyDetails key = await fixture.Feed.AddKeyAsync(await fixture.Feed.AddUserAsync(), ["read"]);

        (HttpStatusCode status, string body) = await Patch(fixture, key, Replace("/permissions", Array.Empty<string>()));

        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
        Assert.That((await Stored(fixture, key)).Permissions, Is.EqualTo("[]"));
        Assert.That((await fixture.LoggedIn(key.PlaintextKey)).Permissions, Is.Empty);
    }

    [Test, Parallelizable]
    public async Task UpdateApiKey_PermissionsCreateAccepts_StoresThem(
        [Values] bool postgres,
        [Values("admin", "read", "write", "enroll", "alert", "admin,read,write,enroll", "read,read")] string permissions) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        ApiKeyDetails key = await fixture.Feed.AddKeyAsync(await fixture.Feed.AddUserAsync(), ["read"]);
        string[] granted = permissions.Split(',');

        (HttpStatusCode status, string body) = await Patch(fixture, key, Replace("/permissions", granted));

        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
        Assert.That((await Stored(fixture, key)).Permissions, Is.EqualTo(Json.WriteString(granted)));
    }

    [Test, Parallelizable]
    public async Task UpdateApiKey_StoredUnknownWordsNotPatched_KeepsKeyWorking(
        [Values] bool postgres,
        [Values("[\"read\",\"raed\"]", "[\"raed\"]", "[]")] string permissions) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        ApiKeyDetails key = await fixture.Feed.AddKeyAsync(await fixture.Feed.AddUserAsync(), ["read"]);
        await fixture.Database.Update<ApiKey>().Set(row => row.Permissions == permissions).Where(row => row.Id == key.Id).ExecuteAsync();
        DateTime expiresAt = DateTime.UtcNow.AddDays(1);

        (HttpStatusCode status, string body) = await Patch(fixture, key, Replace("/expiresAt", expiresAt));

        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
        ApiKey stored = await Stored(fixture, key);
        Assert.That(stored.ExpiresAt, Is.Not.Null);
        Assert.That(stored.Permissions, Is.EqualTo(permissions));
        await fixture.LoggedIn(key.PlaintextKey);
    }
}
