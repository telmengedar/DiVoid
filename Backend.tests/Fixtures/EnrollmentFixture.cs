using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Backend.Models.Auth;
using Backend.Models.Users;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Pooshit.AspNetCore.Services.Patches;
using Pooshit.Http;
using Pooshit.Http.Paths;
using Pooshit.Json;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Tokens;

namespace Backend.tests.Fixtures;

/// <summary>A real HTTP host with captured logs, an admin key and shortcuts for the enrollment and exchange routes.</summary>
public sealed class EnrollmentFixture : IDisposable {
    const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";

    EnrollmentFixture(NodeChangeFeedFixture feed, LogCapture log) {
        Feed = feed;
        Log = log;
    }

    /// <summary>The host and its database.</summary>
    public NodeChangeFeedFixture Feed { get; }

    /// <summary>Everything the host logs.</summary>
    public LogCapture Log { get; }

    /// <summary>The database of the host.</summary>
    public IEntityManager Database => Feed.Database;

    /// <summary>A key with every permission an admin has.</summary>
    public string AdminKey { get; private set; } = "";

    /// <summary>Starts a host on a disposable database.</summary>
    /// <param name="postgres">Whether PostgreSQL is selected.</param>
    /// <param name="authEnabled">Whether authentication is enabled.</param>
    /// <param name="timeZone">The time zone of the PostgreSQL database, reached the way the service does.</param>
    /// <returns>The started host.</returns>
    public static async Task<EnrollmentFixture> CreateAsync(bool postgres, bool authEnabled = true, string? timeZone = null) {
        LogCapture log = new();
        NodeChangeFeedFixture feed = await NodeChangeFeedFixture.CreateAsync(postgres, authEnabled: authEnabled, configureServices: services => services.AddSingleton<ILoggerProvider>(log), timeZone: timeZone);
        EnrollmentFixture fixture = new(feed, log);
        fixture.AdminKey = await fixture.AddKeyAsync(await feed.AddUserAsync(), "admin", "read", "write");
        return fixture;
    }

    /// <summary>Makes a well-formed key the way a redeeming machine does.</summary>
    /// <param name="keyId">The key id, random when absent.</param>
    /// <returns>The full key.</returns>
    public static string NewKey(string? keyId = null) => $"{keyId ?? RandomNumberGenerator.GetString(Alphabet, 12)}.{RandomNumberGenerator.GetString(Alphabet, 24)}";

    /// <summary>Adds a key of today's admin way.</summary>
    /// <param name="userId">The owning user.</param>
    /// <param name="permissions">The permissions of the key.</param>
    /// <returns>The full key.</returns>
    public async Task<string> AddKeyAsync(long userId, params string[] permissions) => (await Feed.AddKeyAsync(userId, permissions)).PlaintextKey;

    /// <summary>Sends a request with an optional bearer and body.</summary>
    /// <param name="method">The HTTP verb.</param>
    /// <param name="path">The path below the host.</param>
    /// <param name="bearer">The bearer value, none when absent.</param>
    /// <param name="json">The JSON body, none when absent.</param>
    /// <returns>Status and body of the answer.</returns>
    public async Task<(HttpStatusCode Status, string Body)> Send(HttpMethod method, string path, string? bearer, string? json = null) {
        IHttpService http = Feed.HttpService();
        using HttpRequestMessage request = await http.CreateRequest(Rest.Path(TestSetup.BaseUrl, path), method, null);
        if (bearer != null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        if (json != null)
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await http.Send<HttpResponseMessage>(request, null);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    /// <summary>Requests an enrollment.</summary>
    /// <param name="bearer">The key of the caller.</param>
    /// <param name="parameters">The enrollment to create.</param>
    /// <returns>Status and body of the answer.</returns>
    public Task<(HttpStatusCode Status, string Body)> Enroll(string? bearer, EnrollmentParameters parameters) =>
        Send(HttpMethod.Post, "api/apikeys/enrollments", bearer, Json.WriteString(parameters, JsonOptions.RestApi));

    /// <summary>Creates an enrollment as admin.</summary>
    /// <param name="parameters">The enrollment to create.</param>
    /// <returns>The created enrollment.</returns>
    public async Task<EnrollmentDetails> Enrolled(EnrollmentParameters parameters) {
        (HttpStatusCode status, string body) = await Enroll(AdminKey, parameters);
        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
        return Json.Read<EnrollmentDetails>(body);
    }

    /// <summary>Requests a redemption without a login.</summary>
    /// <param name="token">The one-time token.</param>
    /// <param name="key">The new key.</param>
    /// <returns>Status and body of the answer.</returns>
    public Task<(HttpStatusCode Status, string Body)> Redeem(string? token, string? key) =>
        Send(HttpMethod.Post, "api/apikeys/enrollments/redemptions", null, Json.WriteString(new RedemptionParameters { Token = token, Key = key }, JsonOptions.RestApi));

    /// <summary>Requests the exchange of the calling key.</summary>
    /// <param name="bearer">The key of the caller.</param>
    /// <param name="key">The new key.</param>
    /// <param name="release">The release for the calling key.</param>
    /// <returns>Status and body of the answer.</returns>
    public Task<(HttpStatusCode Status, string Body)> Exchange(string? bearer, string? key, string? release) =>
        Send(HttpMethod.Post, "api/apikeys/me/exchanges", bearer, Json.WriteString(new ExchangeParameters { Key = key, Release = release }, JsonOptions.RestApi));

    /// <summary>Requests the release of a key.</summary>
    /// <param name="bearer">The key of the caller.</param>
    /// <param name="keyId">The key id of the key to be exchanged.</param>
    /// <returns>Status and body of the answer.</returns>
    public Task<(HttpStatusCode Status, string Body)> Release(string? bearer, string keyId) =>
        Send(HttpMethod.Post, Rest.Path("api", "apikeys", keyId, "releases"), bearer);

    /// <summary>Releases a key as admin.</summary>
    /// <param name="key">The full key to be exchanged.</param>
    /// <returns>The release.</returns>
    public async Task<string> ReleaseFor(string key) {
        (HttpStatusCode status, string body) = await Release(AdminKey, key[..12]);
        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
        return Json.Read<ReleaseDetails>(body).Release;
    }

    /// <summary>Patches one property as admin.</summary>
    /// <param name="path">The patched resource.</param>
    /// <param name="property">The patch path of the property.</param>
    /// <param name="value">The new value.</param>
    /// <returns>Status and body of the answer.</returns>
    public Task<(HttpStatusCode Status, string Body)> Patch(string path, string property, object value) =>
        Send(HttpMethod.Patch, path, AdminKey, Json.WriteString(new[] { new PatchOperation { Op = "replace", Path = property, Value = value } }, JsonOptions.RestApi));

    /// <summary>Asserts a bearer value logs in and returns who it is.</summary>
    /// <param name="key">The bearer value.</param>
    /// <returns>The logged in user with the permissions of the key.</returns>
    public async Task<UserDetails> LoggedIn(string key) {
        (HttpStatusCode status, string body) = await Send(HttpMethod.Get, "api/users/me", key);
        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
        return Json.Read<UserDetails>(body);
    }

    /// <summary>Asserts a bearer value does not log in.</summary>
    /// <param name="key">The bearer value.</param>
    /// <returns>The asynchronous check.</returns>
    public async Task AssertNoLogin(string key) {
        (HttpStatusCode status, string body) = await Send(HttpMethod.Get, "api/users/me", key);
        Assert.That(status, Is.EqualTo(HttpStatusCode.Unauthorized), body);
    }

    /// <summary>Counts the key rows of a user, waiting ones included.</summary>
    /// <param name="userId">The owning user.</param>
    /// <returns>The number of rows.</returns>
    public Task<long> CountKeys(long userId) => Database.Load<ApiKey>(DB.Count()).Where(k => k.UserId == userId).ExecuteScalarAsync<long>();

    /// <summary>Counts the users with a name.</summary>
    /// <param name="name">The name.</param>
    /// <returns>The number of users.</returns>
    public Task<long> CountUsers(string name) => Database.Load<User>(DB.Count()).Where(u => u.Name == name).ExecuteScalarAsync<long>();

    /// <summary>The values the log recorded for one field of an event.</summary>
    /// <param name="message">The start of the message.</param>
    /// <param name="field">The structured field.</param>
    /// <returns>The recorded values.</returns>
    public object?[] Logged(string message, string field) => Log.Entries
        .Where(entry => entry.Fields.TryGetValue("{OriginalFormat}", out object? format) && format is string text && text.StartsWith(message))
        .Select(entry => entry.Fields[field]).ToArray();

    /// <inheritdoc />
    public void Dispose() => Feed.Dispose();
}
