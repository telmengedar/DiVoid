using System.Net;
using Backend.Models.Auth;
using Backend.Models.Users;
using Backend.tests.Fixtures;
using Pooshit.AspNetCore.Services.Errors;
using Pooshit.AspNetCore.Services.Patches;
using Pooshit.Http.Paths;
using Pooshit.Json;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Tokens;

namespace Backend.tests.Tests;

/// <summary>Checks which users an API key can be created for or moved to over HTTP with authentication enabled.</summary>
[TestFixture, Parallelizable]
public class ApiKeyUserHttpTests {
    static Task<(HttpStatusCode Status, string Body)> Create(EnrollmentFixture fixture, string user) =>
        fixture.Send(HttpMethod.Post, Rest.Path("api", "apikeys"), fixture.AdminKey, $$"""{{{user}}"permissions":["read"]}""");

    static Task<long> CountAllKeys(EnrollmentFixture fixture) => fixture.Database.Load<ApiKey>(DB.Count()).ExecuteScalarAsync<long>();

    static Task<(HttpStatusCode Status, string Body)> PatchKey(EnrollmentFixture fixture, long keyRowId, params PatchOperation[] patches) =>
        fixture.Send(HttpMethod.Patch, Rest.Path("api", "apikeys", keyRowId.ToString()), fixture.AdminKey, Json.WriteString(patches, JsonOptions.RestApi));

    static PatchOperation Replace(string path, object value) => new() { Op = "replace", Path = path, Value = value };

    static Task<ApiKey> LoadKey(EnrollmentFixture fixture, long keyRowId) =>
        fixture.Database.Load<ApiKey>().Where(k => k.Id == keyRowId).ExecuteEntityAsync();

    static Task<long> AddUser(EnrollmentFixture fixture, long id) =>
        fixture.Database.Insert<User>()
            .Columns(u => u.Id, u => u.Name, u => u.Enabled, u => u.Permissions, u => u.CreatedAt)
            .Values(id, "key-owner", true, "[]", DateTime.UtcNow)
            .ExecuteAsync();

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

    [Test, Parallelizable]
    public async Task PatchApiKey_UnknownUser_IsRefusedAndKeepsKey([Values] bool postgres,
            [Values("replace:/userId:0", "replace:/userId:987654", "replace:/UserID:987654", "add:/userId:987654")] string patch) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        long userId = await fixture.Feed.AddUserAsync();
        ApiKeyDetails key = await fixture.Feed.AddKeyAsync(userId, ["read"]);
        string[] parts = patch.Split(':');

        (HttpStatusCode status, string body) = await PatchKey(fixture, key.Id!.Value,
            Replace("/enabled", false),
            new PatchOperation { Op = parts[0], Path = parts[1], Value = long.Parse(parts[2]) },
            Replace("/permissions", new[] { "write" }));

        Assert.That(status, Is.EqualTo(HttpStatusCode.NotFound), body);
        Assert.That(Json.Read<ErrorResponse>(body).Text, Does.Contain("User"));
        ApiKey row = await LoadKey(fixture, key.Id.Value);
        Assert.That(row.UserId, Is.EqualTo(userId));
        Assert.That(row.Enabled, Is.True);
        Assert.That(Json.Read<string[]>(row.Permissions), Is.EqualTo(new[] { "read" }));
        await fixture.LoggedIn(key.PlaintextKey);
    }

    [Test, Parallelizable]
    public async Task PatchApiKey_ExistingValueWithMissingResult_IsRefusedAndKeepsKey([Values] bool postgres,
            [Values("add", "remove", "flag", "unflag")] string op) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        await AddUser(fixture, 1536);
        await AddUser(fixture, 1280);
        ApiKeyDetails key = await fixture.Feed.AddKeyAsync(1536, ["read"]);

        (HttpStatusCode status, string body) = await PatchKey(fixture, key.Id!.Value,
            new PatchOperation { Op = op, Path = "/userId", Value = 1280L });

        Assert.That(status, Is.EqualTo(HttpStatusCode.NotFound), body);
        Assert.That((await LoadKey(fixture, key.Id.Value)).UserId, Is.EqualTo(1536));
    }

    [Test, Parallelizable]
    public async Task PatchApiKey_MissingValueWithExistingResult_MovesKey([Values] bool postgres) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        await AddUser(fixture, 1536);
        await AddUser(fixture, 1280);
        ApiKeyDetails key = await fixture.Feed.AddKeyAsync(1536, ["read"]);

        (HttpStatusCode status, string body) = await PatchKey(fixture, key.Id!.Value,
            new PatchOperation { Op = "remove", Path = "/userId", Value = 256L });

        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
        Assert.That((await LoadKey(fixture, key.Id.Value)).UserId, Is.EqualTo(1280));
    }

    [Test, Parallelizable]
    public async Task PatchApiKey_DisabledUser_MovesKey([Values] bool postgres) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        ApiKeyDetails key = await fixture.Feed.AddKeyAsync(await fixture.Feed.AddUserAsync(), ["read"]);
        long target = await fixture.Feed.AddUserAsync();
        (HttpStatusCode disabled, string disabledBody) = await fixture.Patch(Rest.Path("api", "users", target.ToString()), "/enabled", false);
        Assert.That(disabled, Is.EqualTo(HttpStatusCode.OK), disabledBody);

        (HttpStatusCode status, string body) = await PatchKey(fixture, key.Id!.Value, Replace("/userId", target));

        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
        Assert.That(Json.Read<ApiKeyDetails>(body).UserId, Is.EqualTo(target));
        Assert.That((await LoadKey(fixture, key.Id.Value)).UserId, Is.EqualTo(target));
        await fixture.AssertNoLogin(key.PlaintextKey);
    }

    [Test, Parallelizable]
    public async Task PatchApiKey_MissingStoredUser_PatchesOtherProperties([Values] bool postgres) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        long userId = await fixture.Feed.AddUserAsync();
        ApiKeyDetails key = await fixture.Feed.AddKeyAsync(userId, ["read"]);
        Assert.That(await fixture.Database.Delete<User>().Where(u => u.Id == userId).ExecuteAsync(), Is.EqualTo(1));

        (HttpStatusCode status, string body) = await PatchKey(fixture, key.Id!.Value, Replace("/enabled", false));

        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
        ApiKey row = await LoadKey(fixture, key.Id.Value);
        Assert.That(row.Enabled, Is.False);
        Assert.That(row.UserId, Is.EqualTo(userId));
    }

    [Test, Parallelizable]
    public async Task PatchApiKey_MissingStoredUserNamedAgain_IsRefused([Values] bool postgres) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        long userId = await fixture.Feed.AddUserAsync();
        ApiKeyDetails key = await fixture.Feed.AddKeyAsync(userId, ["read"]);
        Assert.That(await fixture.Database.Delete<User>().Where(u => u.Id == userId).ExecuteAsync(), Is.EqualTo(1));

        (HttpStatusCode status, string body) = await PatchKey(fixture, key.Id!.Value, Replace("/userId", userId));

        Assert.That(status, Is.EqualTo(HttpStatusCode.NotFound), body);
        Assert.That((await LoadKey(fixture, key.Id.Value)).UserId, Is.EqualTo(userId));
    }

    [Test, Parallelizable]
    public async Task PatchApiKey_NullUserId_IsRefusedAndKeepsKey([Values] bool postgres) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        long userId = await fixture.Feed.AddUserAsync();
        ApiKeyDetails key = await fixture.Feed.AddKeyAsync(userId, ["read"]);

        (HttpStatusCode status, string body) = await PatchKey(fixture, key.Id!.Value, Replace("/userId", null!));

        Assert.That(status, Is.EqualTo(HttpStatusCode.NotFound), body);
        Assert.That((await LoadKey(fixture, key.Id.Value)).UserId, Is.EqualTo(userId));
    }
}
