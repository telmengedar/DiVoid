using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Backend.Models.Auth;
using Backend.Models.GoogleCloudAlerts;
using Backend.Models.Messages;
using Backend.Models.Users;
using Backend.Modules;
using Backend.Services.Auth;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Pooshit.Http;
using Pooshit.Http.Paths;
using Pooshit.Json;
using Pooshit.Ocelot.Entities;

namespace Backend.tests.Fixtures;

/// <summary>A host with the alert receiver over an isolated database, with a recipient and an alert key.</summary>
public sealed class AlertFixture : IDisposable {
    /// <summary>The path of the webhook.</summary>
    public const string Path = "api/alerts/google-cloud";

    /// <summary>The configured tag.</summary>
    public const string Tag = "teams";

    readonly IHost host;
    readonly EmbeddingPostgresDatabase? postgres;
    readonly IHttpService http;

    AlertFixture(IHost host, EmbeddingPostgresDatabase? postgres, LogCapture logs) {
        this.host = host;
        this.postgres = postgres;
        Logs = logs;
        http = new HttpService(host.GetTestServer().CreateHandler());
    }

    /// <summary>The captured log.</summary>
    public LogCapture Logs { get; }

    /// <summary>The application services.</summary>
    public IServiceProvider Services => host.Services;

    /// <summary>The application persistence.</summary>
    public IEntityManager Database => host.Services.GetRequiredService<IEntityManager>();

    /// <summary>The user who receives the alerts.</summary>
    public long RecipientId { get; private set; }

    /// <summary>The user who sends the alerts.</summary>
    public long SenderId { get; private set; }

    /// <summary>The alert key of the sender.</summary>
    public string Key { get; private set; } = "";

    /// <summary>The row of the alert key.</summary>
    public long KeyRowId { get; private set; }

    /// <summary>Starts a host with a recipient, a sender and its alert key.</summary>
    /// <param name="postgres">Whether to run on PostgreSQL.</param>
    /// <param name="configureServices">Further replacements of application services.</param>
    /// <returns>The running fixture.</returns>
    public static async Task<AlertFixture> CreateAsync(bool postgres = false, Action<IServiceCollection>? configureServices = null) {
        EmbeddingPostgresDatabase? pg = null;
        if (postgres) {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("POSTGRES_CONNECTION")))
                Assert.Ignore("POSTGRES_CONNECTION is required for the concurrent alert checks.");
            pg = new EmbeddingPostgresDatabase();
        }

        LogCapture logs = new();
        IHost host = TestSetup.CreateTestHost([new GoogleCloudAlertsModule()], services => {
            if (pg != null) {
                services.RemoveAll<IEntityManager>();
                services.AddSingleton(pg.Entities);
            }
            services.AddSingleton<ILoggerProvider>(logs);
            configureServices?.Invoke(services);
        }, Configuration(TestRunDirectory.DatabasePath("alerts-" + Guid.NewGuid().ToString("N"))));
        await host.StartAsync();

        AlertFixture fixture = new(host, pg, logs);
        fixture.RecipientId = await fixture.AddUserAsync("recipient");
        Assert.That(fixture.RecipientId, Is.EqualTo(1));
        fixture.SenderId = await fixture.AddUserAsync("google-cloud-alerts");
        ApiKeyDetails key = await fixture.AddKeyAsync(fixture.SenderId, "alert");
        fixture.Key = key.PlaintextKey;
        fixture.KeyRowId = key.Id!.Value;
        return fixture;
    }

    /// <summary>The settings of an enabled receiver which delivers to the first user.</summary>
    /// <param name="database">The SQLite database file.</param>
    /// <returns>The settings.</returns>
    public static Dictionary<string, string?> Configuration(string database) => new() {
        ["Database:Source"] = database,
        ["Auth:Enabled"] = "true",
        ["Keycloak:Audience"] = "divoid-tests",
        ["DIVOID_KEY_PEPPER"] = "alert-test-pepper-0000000000000000000000000",
        ["GoogleCloudAlerts:RecipientId"] = "1",
        ["GoogleCloudAlerts:Tag"] = Tag
    };

    /// <summary>Adds an enabled user.</summary>
    /// <param name="name">The name.</param>
    /// <returns>The user identifier.</returns>
    public Task<long> AddUserAsync(string name) => Database.Insert<User>()
        .Columns(user => user.Name, user => user.Enabled, user => user.Permissions, user => user.CreatedAt)
        .Values(name, true, "[]", DateTime.UtcNow).ReturnID().ExecuteAsync();

    /// <summary>Adds a key.</summary>
    /// <param name="userId">The owning user.</param>
    /// <param name="permissions">The permissions of the key.</param>
    /// <returns>The key with its plaintext.</returns>
    public Task<ApiKeyDetails> AddKeyAsync(long userId, params string[] permissions) =>
        Services.GetRequiredService<IApiKeyService>().CreateApiKey(new ApiKeyParameters { UserId = userId, Permissions = permissions });

    /// <summary>Builds the basic header Google sends.</summary>
    /// <param name="password">The password, the key of the sender when absent.</param>
    /// <returns>The header.</returns>
    public AuthenticationHeaderValue Basic(string? password = null) =>
        new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("google-cloud-alerts:" + (password ?? Key))));

    /// <summary>Posts content to the webhook.</summary>
    /// <param name="content">The body.</param>
    /// <param name="authorization">The credentials, none when absent.</param>
    /// <returns>The response.</returns>
    public async Task<HttpResponseMessage> SendAsync(HttpContent content, AuthenticationHeaderValue? authorization) {
        using HttpRequestMessage request = new(HttpMethod.Post, Rest.Path(TestSetup.BaseUrl, Path));
        request.Headers.Authorization = authorization;
        request.Content = content;
        return await http.Send<HttpResponseMessage>(request, null);
    }

    /// <summary>Posts a body with the alert key.</summary>
    /// <param name="body">The body.</param>
    /// <returns>The status of the answer.</returns>
    public async Task<HttpStatusCode> PostAsync(string body) {
        using HttpResponseMessage response = await SendAsync(new StringContent(body, Encoding.UTF8, "application/json"), Basic());
        return response.StatusCode;
    }

    /// <summary>Posts bytes with the alert key.</summary>
    /// <param name="body">The body.</param>
    /// <returns>The status of the answer.</returns>
    public async Task<HttpStatusCode> PostAsync(byte[] body) {
        using HttpResponseMessage response = await SendAsync(new ByteArrayContent(body), Basic());
        return response.StatusCode;
    }

    /// <summary>Builds a webhook body.</summary>
    /// <param name="incident">The fields of the incident.</param>
    /// <param name="version">The schema version.</param>
    /// <returns>The body.</returns>
    public static string Body(Dictionary<string, object> incident, string version = "1.2") =>
        Json.WriteString(new Dictionary<string, object> { ["version"] = version, ["incident"] = incident });

    /// <summary>Builds the fields of an incident.</summary>
    /// <param name="state">The state.</param>
    /// <param name="ended">The closing time, left out when 0.</param>
    /// <param name="id">The incident id.</param>
    /// <returns>The fields.</returns>
    public static Dictionary<string, object> Incident(string state = "open", long ended = 0, string id = "incident-1") {
        Dictionary<string, object> incident = new() {
            ["incident_id"] = id, ["state"] = state, ["policy_name"] = "No running pod", ["started_at"] = 1798430220L
        };
        if (ended != 0)
            incident["ended_at"] = ended;
        return incident;
    }

    /// <summary>The stored messages.</summary>
    /// <returns>The messages in insertion order.</returns>
    public async Task<List<Message>> MessagesAsync() {
        List<Message> messages = new();
        await foreach (Message message in Database.Load<Message>().OrderBy(message => message.Id).ExecuteEntitiesAsync())
            messages.Add(message);
        return messages;
    }

    /// <summary>The stored incident states.</summary>
    /// <returns>The states.</returns>
    public async Task<List<GoogleCloudIncident>> IncidentsAsync() {
        List<GoogleCloudIncident> incidents = new();
        await foreach (GoogleCloudIncident incident in Database.Load<GoogleCloudIncident>().ExecuteEntitiesAsync())
            incidents.Add(incident);
        return incidents;
    }

    /// <summary>The logged entries whose message starts with a text.</summary>
    /// <param name="start">The start of the message.</param>
    /// <returns>Level and structured fields of the entries.</returns>
    public (LogLevel Level, IReadOnlyDictionary<string, object?> Fields)[] Logged(string start) => Logs.Entries
        .Where(entry => entry.Fields.TryGetValue("{OriginalFormat}", out object? format) && format is string text && text.StartsWith(start))
        .Select(entry => (entry.Level, entry.Fields)).ToArray();

    /// <inheritdoc />
    public void Dispose() {
        host.Dispose();
        postgres?.Dispose();
    }
}
