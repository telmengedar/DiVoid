using System.Net;
using Backend.Models.Auth;
using Backend.tests.Fixtures;
using Pooshit.AspNetCore.Services.Patches;
using Pooshit.Http.Paths;
using Pooshit.Json;

namespace Backend.tests.Tests;

/// <summary>Checks which log lines creating and changing an API key over HTTP leaves behind.</summary>
[TestFixture, Parallelizable]
public class ApiKeyLogHttpTests {
    const string Created = "event=apikey.created";
    const string Updated = "event=apikey.updated";

    static Task<(HttpStatusCode Status, string Body)> Create(EnrollmentFixture fixture, string? bearer, long userId) =>
        fixture.Send(HttpMethod.Post, Rest.Path("api", "apikeys"), bearer, $$"""{"userId":{{userId}},"permissions":["read"]}""");

    static Task<(HttpStatusCode Status, string Body)> Update(EnrollmentFixture fixture, string? bearer, long keyRowId, params PatchOperation[] patches) =>
        fixture.Send(HttpMethod.Patch, Rest.Path("api", "apikeys", keyRowId.ToString()), bearer, Json.WriteString(patches, JsonOptions.RestApi));

    static PatchOperation Replace(string path, object value) => new() { Op = "replace", Path = path, Value = value };

    static IReadOnlyDictionary<string, object?>[] Lines(EnrollmentFixture fixture, string line) => fixture.Log.Entries
        .Select(entry => entry.Fields)
        .Where(fields => fields.TryGetValue("{OriginalFormat}", out object? format) && format is string text && text.StartsWith(line))
        .ToArray();

    static void AssertNoSecret(EnrollmentFixture fixture, params string[] keys) {
        foreach (string key in keys)
            Assert.That(fixture.Log.Messages, Has.None.Contains(key.Split('.')[1]));
    }

    [Test, Parallelizable]
    public async Task CreateApiKey_ByAdmin_LogsCallerKeyAndUser([Values] bool postgres) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        long? admin = (await fixture.LoggedIn(fixture.AdminKey)).Id;
        long userId = await fixture.Feed.AddUserAsync();
        int before = Lines(fixture, Created).Length;

        (HttpStatusCode status, string body) = await Create(fixture, fixture.AdminKey, userId);

        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
        ApiKeyDetails key = Json.Read<ApiKeyDetails>(body);
        IReadOnlyDictionary<string, object?> line = Lines(fixture, Created).Skip(before).Single();
        Assert.That(line["KeyId"], Is.EqualTo(key.KeyId));
        Assert.That(line["UserId"], Is.EqualTo(userId));
        Assert.That(line["CreatedBy"], Is.EqualTo(admin));
        AssertNoSecret(fixture, fixture.AdminKey, key.PlaintextKey);
    }

    [Test, Parallelizable]
    public async Task CreateApiKey_UnknownUser_LogsNoCreation([Values] bool postgres) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        int before = Lines(fixture, Created).Length;

        (HttpStatusCode status, string body) = await Create(fixture, fixture.AdminKey, 987654);

        Assert.That(status, Is.EqualTo(HttpStatusCode.NotFound), body);
        Assert.That(Lines(fixture, Created), Has.Length.EqualTo(before));
    }

    [Test, Parallelizable]
    public async Task UpdateApiKey_MovedKey_LogsCallerKeyAndBothUsers([Values] bool postgres) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        long? admin = (await fixture.LoggedIn(fixture.AdminKey)).Id;
        long previous = await fixture.Feed.AddUserAsync();
        long target = await fixture.Feed.AddUserAsync();
        ApiKeyDetails key = await fixture.Feed.AddKeyAsync(previous, ["read"]);

        (HttpStatusCode status, string body) = await Update(fixture, fixture.AdminKey, key.Id!.Value, Replace("/userId", target));

        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
        IReadOnlyDictionary<string, object?> line = Lines(fixture, Updated).Single();
        Assert.That(line["ApiKeyId"], Is.EqualTo(key.Id));
        Assert.That(line["KeyId"], Is.EqualTo(key.KeyId));
        Assert.That(line["PreviousUserId"], Is.EqualTo(previous));
        Assert.That(line["UserId"], Is.EqualTo(target));
        Assert.That(line["UpdatedBy"], Is.EqualTo(admin));
        Assert.That(line["Properties"], Is.EqualTo("/userId"));
        AssertNoSecret(fixture, fixture.AdminKey, key.PlaintextKey);
    }

    [Test, Parallelizable]
    public async Task UpdateApiKey_UserUnchanged_LogsCallerKeyUserAndProperties([Values] bool postgres) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        long? admin = (await fixture.LoggedIn(fixture.AdminKey)).Id;
        long userId = await fixture.Feed.AddUserAsync();
        ApiKeyDetails key = await fixture.Feed.AddKeyAsync(userId, ["read"]);

        (HttpStatusCode status, string body) = await Update(fixture, fixture.AdminKey, key.Id!.Value,
            Replace("/permissions", new[] { "read", "write" }), Replace("/enabled", false));

        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
        IReadOnlyDictionary<string, object?> line = Lines(fixture, Updated).Single();
        Assert.That(line["KeyId"], Is.EqualTo(key.KeyId));
        Assert.That(line["PreviousUserId"], Is.EqualTo(userId));
        Assert.That(line["UserId"], Is.EqualTo(userId));
        Assert.That(line["UpdatedBy"], Is.EqualTo(admin));
        Assert.That(line["Properties"], Is.EqualTo("/permissions,/enabled"));
    }

    [Test, Parallelizable]
    public async Task UpdateApiKey_RefusedAfterWrite_LogsNoUpdate([Values] bool postgres) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);
        ApiKeyDetails key = await fixture.Feed.AddKeyAsync(await fixture.Feed.AddUserAsync(), ["read"]);

        (HttpStatusCode status, string body) = await Update(fixture, fixture.AdminKey, key.Id!.Value, Replace("/userId", 987654L));

        Assert.That(status, Is.EqualTo(HttpStatusCode.NotFound), body);
        Assert.That(Lines(fixture, Updated), Is.Empty);
    }

    [Test, Parallelizable]
    public async Task UpdateApiKey_UnknownKey_LogsNoUpdate([Values] bool postgres) {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(postgres);

        (HttpStatusCode status, string body) = await Update(fixture, fixture.AdminKey, 987654, Replace("/enabled", false));

        Assert.That(status, Is.EqualTo(HttpStatusCode.NotFound), body);
        Assert.That(Lines(fixture, Updated), Is.Empty);
    }

    [Test, Parallelizable]
    public async Task UpdateApiKey_CommitFails_LogsNoUpdate() {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(false);
        long userId = await fixture.Feed.AddUserAsync();
        ApiKeyDetails key = await fixture.Feed.AddKeyAsync(userId, ["read"]);
        long target = await fixture.Feed.AddUserAsync();
        await fixture.Database.DBClient.NonQueryAsync("CREATE TABLE key_parent(id INTEGER PRIMARY KEY)");
        await fixture.Database.DBClient.NonQueryAsync("CREATE TABLE key_child(parent INTEGER REFERENCES key_parent(id) DEFERRABLE INITIALLY DEFERRED)");
        await fixture.Database.DBClient.NonQueryAsync("CREATE TRIGGER reject_key_commit AFTER UPDATE OF userid ON apikey BEGIN INSERT INTO key_child(parent) VALUES(1); END");

        (HttpStatusCode status, string body) = await Update(fixture, fixture.AdminKey, key.Id!.Value, Replace("/userId", target));

        Assert.That(status, Is.EqualTo(HttpStatusCode.InternalServerError), body);
        Assert.That((await fixture.Feed.Keys.GetApiKeyById(key.Id!.Value)).UserId, Is.EqualTo(userId));
        Assert.That(Lines(fixture, Updated), Is.Empty);
    }

    [Test, Parallelizable]
    public async Task UpdateApiKey_AuthDisabled_LogsNoCaller() {
        using EnrollmentFixture fixture = await EnrollmentFixture.CreateAsync(false, authEnabled: false);
        long userId = await fixture.Feed.AddUserAsync();
        int before = Lines(fixture, Created).Length;

        (HttpStatusCode created, string createdBody) = await Create(fixture, null, userId);
        Assert.That(created, Is.EqualTo(HttpStatusCode.OK), createdBody);
        (HttpStatusCode updated, string updatedBody) = await Update(fixture, null, Json.Read<ApiKeyDetails>(createdBody).Id!.Value, Replace("/enabled", false));

        Assert.That(updated, Is.EqualTo(HttpStatusCode.OK), updatedBody);
        Assert.That(Lines(fixture, Created).Skip(before).Single()["CreatedBy"], Is.Null);
        Assert.That(Lines(fixture, Updated).Single()["UpdatedBy"], Is.Null);
    }
}
