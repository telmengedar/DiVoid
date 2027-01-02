using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Backend.Models.Auth;
using Backend.Models.Messages;
using Backend.Models.ScriptRequests;
using Backend.Models.Users;
using Backend.Modules;
using Backend.Services.Auth;
using Backend.Services.ScriptRequests;
using Backend.Services.Settings;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Pooshit.Http;
using Pooshit.Http.Paths;
using Pooshit.Json;
using Pooshit.Ocelot.Entities;

namespace Backend.tests.Fixtures;

/// <summary>A host with script requests over an isolated database, with one releaser, one agent and its own scripts.</summary>
public sealed class ScriptRequestFixture : IDisposable {
    /// <summary>The script text of the promote script.</summary>
    public const string Text = "#!/bin/sh\necho \"$1\"\n";

    /// <summary>The declaration of the promote script.</summary>
    public const string Declaration = """
        {"parameters":[{"name":"repository","repository":true},{"name":"commit","pattern":"[0-9a-f]{40}"},{"name":"target","pattern":"master|main"}],
         "timeLimitSeconds":600,"link":"https://example.org/{repository}/compare/{target}...{commit}"}
        """;

    /// <summary>A commit in the allowed form.</summary>
    public const string Commit = "0123456789012345678901234567890123456789";

    const string Authority = "https://test-keycloak.local/realms/master";
    const string Audience = "divoid-test-client";

    readonly IHost host;
    readonly RSA rsa;
    readonly RsaSecurityKey signingKey;
    readonly EmbeddingPostgresDatabase? postgres;
    readonly IHttpService http;

    ScriptRequestFixture(IHost host, RSA rsa, RsaSecurityKey signingKey, EmbeddingPostgresDatabase? postgres, FakeTimeProvider clock, LogCapture logs, string scripts, FakeScriptRunner runner) {
        this.host = host;
        this.rsa = rsa;
        this.signingKey = signingKey;
        this.postgres = postgres;
        Clock = clock;
        Logs = logs;
        Scripts = scripts;
        Runner = runner;
        http = new HttpService(host.GetTestServer().CreateHandler());
    }

    /// <summary>The clock of the requests.</summary>
    public FakeTimeProvider Clock { get; }

    /// <summary>The captured log.</summary>
    public LogCapture Logs { get; }

    /// <summary>The directory holding the known scripts.</summary>
    public string Scripts { get; }

    /// <summary>The runs the host started.</summary>
    public FakeScriptRunner Runner { get; }

    /// <summary>The application services.</summary>
    public IServiceProvider Services => host.Services;

    /// <summary>The application persistence.</summary>
    public IEntityManager Database => host.Services.GetRequiredService<IEntityManager>();

    /// <summary>The user on the release list.</summary>
    public long ReleaserId { get; private set; }

    /// <summary>The user who asks.</summary>
    public long AgentId { get; private set; }

    /// <summary>The write key of the agent.</summary>
    public string AgentKey { get; private set; } = "";

    /// <summary>Makes the promote script which ships the one this host knows.</summary>
    public void UseShippedPromote() => UseShipped("promote");

    /// <summary>Offers a shipped script.</summary>
    /// <param name="name">The script name.</param>
    public void UseShipped(string name) {
        string shipped = System.IO.Path.Combine(AppContext.BaseDirectory, "scripts", name);
        WriteScript(Scripts, name, File.ReadAllText(shipped + ".json"), File.ReadAllText(shipped + ".sh"));
    }

    /// <summary>Asks over HTTP to change workflow files.</summary>
    /// <param name="target">The target branch.</param>
    /// <param name="files">The files.</param>
    /// <returns>Status and text of the answer.</returns>
    public Task<(HttpStatusCode Status, string Body)> WorkflowAsync(string target, params ScriptFile[] files) =>
        SendAsync(HttpMethod.Post, Url(), AgentKey, Json.WriteString(new ScriptRequestParameters {
            Script = "workflow", Reason = "build", Files = files,
            Parameters = new() { ["repository"] = "owner/name", ["target"] = target }
        }));

    /// <summary>Asks over HTTP to promote.</summary>
    /// <param name="commit">The commit.</param>
    /// <param name="target">The target branch.</param>
    /// <param name="repository">The repository.</param>
    /// <returns>Status and text of the answer.</returns>
    public Task<(HttpStatusCode Status, string Body)> PromoteAsync(string commit = Commit, string target = "master",
        string repository = "owner/name") => SendAsync(HttpMethod.Post, Url(), AgentKey, Json.WriteString(new ScriptRequestParameters {
        Script = "promote", Reason = "release",
        Parameters = new() { ["repository"] = repository, ["commit"] = commit, ["target"] = target }
    }));

    /// <summary>Writes a script with its declaration.</summary>
    /// <param name="directory">The script directory.</param>
    /// <param name="name">The script name.</param>
    /// <param name="declaration">The declaration.</param>
    /// <param name="text">The script text.</param>
    public static void WriteScript(string directory, string name, string declaration, string text = Text) {
        File.WriteAllText(System.IO.Path.Combine(directory, name + ".sh"), text);
        File.WriteAllText(System.IO.Path.Combine(directory, name + ".json"), declaration);
    }

    /// <summary>The configuration of a host on which the feature is on.</summary>
    /// <returns>The settings.</returns>
    public static Dictionary<string, string?> Configuration() => new() {
        ["Database:Source"] = TestRunDirectory.DatabasePath("scripts-" + Guid.NewGuid().ToString("N")),
        ["Auth:Enabled"] = "true",
        ["Keycloak:Authority"] = Authority,
        ["Keycloak:Audience"] = Audience,
        ["DIVOID_KEY_PEPPER"] = "script-test-pepper-000000000000000000000000",
        ["Scripts:Releasers:0"] = "1"
    };

    /// <summary>The name of the repository setting.</summary>
    public const string RepositoriesSetting = "script-requests.repositories";

    /// <summary>An address nothing listens on, so that no test reaches GitHub.</summary>
    public static GitHubAddresses Unreachable { get; } = new("http://127.0.0.1:1", "http://127.0.0.1:1");

    /// <summary>Starts a host.</summary>
    /// <param name="onPostgres">Whether to run on PostgreSQL.</param>
    /// <param name="expiryWorker">Whether overdue requests are ended in the background.</param>
    /// <param name="github">The GitHub the app of the host belongs to, no app without one.</param>
    /// <param name="processes">A runner which starts processes, in place of the fake one.</param>
    /// <param name="settings">Further configuration.</param>
    /// <param name="api">A stand-in API offered as the access <c>api</c>.</param>
    /// <param name="limits">What a free change may use, null for the module's own.</param>
    /// <param name="queryLimits">What a query may use, null for the module's own.</param>
    /// <returns>The running fixture.</returns>
    public static async Task<ScriptRequestFixture> CreateAsync(bool onPostgres = false, bool expiryWorker = true, GitHubStandIn? github = null,
        IScriptRunner? processes = null, Dictionary<string, string?>? settings = null, ApiStandIn? api = null,
        CallLimits? limits = null, QueryLimits? queryLimits = null) {
        EmbeddingPostgresDatabase? pg = null;
        if (onPostgres) {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("POSTGRES_CONNECTION")))
                Assert.Ignore("POSTGRES_CONNECTION is required for the PostgreSQL checks.");
            pg = new EmbeddingPostgresDatabase();
        }

        string scripts = TestRunDirectory.DatabasePath("known-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scripts);
        WriteScript(scripts, "promote", Declaration);

        RSA rsa = RSA.Create(2048);
        RsaSecurityKey signingKey = new(rsa) { KeyId = "script-key" };
        FakeTimeProvider clock = new(new DateTimeOffset(DateTime.UtcNow.Date.AddHours(DateTime.UtcNow.Hour), TimeSpan.Zero));
        LogCapture logs = new();

        FakeScriptRunner runner = new();
        Dictionary<string, string?> configuration = Configuration();
        if (github != null) {
            configuration["Scripts:GitHubAppId"] = GitHubStandIn.AppId;
            configuration["Scripts:GitHubPrivateKey"] = github.PrivateKey;
        }

        foreach ((string key, string? value) in api == null ? [] : ApiAccesses.Settings(api))
            configuration[key] = value;

        foreach ((string key, string? value) in settings ?? [])
            configuration[key] = value;

        IHost host = TestSetup.CreateTestHost([new ScriptRequestsModule(processes ?? runner, github?.Addresses ?? Unreachable)], services => {
            if (pg != null) {
                services.RemoveAll<IEntityManager>();
                services.AddSingleton(pg.Entities);
            }

            if (!expiryWorker)
                services.Remove(services.Single(service => service.ImplementationType == typeof(ScriptRequestExpiry)));
            if (api != null)
                services.AddHttpClient(ScriptCallRunner.ClientName)
                    .ConfigurePrimaryHttpMessageHandler((handler, _) => api.Trust((SocketsHttpHandler)handler));
            if (limits != null)
                services.AddSingleton(limits);
            if (queryLimits != null)
                services.AddSingleton(queryLimits);
            services.RemoveAll<ScriptCatalog>();
            services.AddSingleton(new ScriptCatalog(scripts));
            services.AddSingleton<TimeProvider>(clock);
            services.AddSingleton<ILoggerProvider>(logs);
            services.Configure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options => {
                OpenIdConnectConfiguration metadata = new() { Issuer = Authority };
                metadata.SigningKeys.Add(signingKey);
                options.Configuration = metadata;
            });
        }, configuration);
        await host.StartAsync();

        ScriptRequestFixture fixture = new(host, rsa, signingKey, pg, clock, logs, scripts, runner);
        fixture.ReleaserId = await fixture.AddUserAsync("releaser", "read");
        Assert.That(fixture.ReleaserId, Is.EqualTo(1));
        fixture.AgentId = await fixture.AddUserAsync("agent", "write");
        fixture.AgentKey = await fixture.AddKeyAsync(fixture.AgentId, "write");
        await fixture.Services.GetRequiredService<ISettingStore>().Set(RepositoriesSetting, new object[] { "owner/name" }, null);
        return fixture;
    }

    /// <summary>Adds a user.</summary>
    /// <param name="name">The name.</param>
    /// <param name="permissions">The permissions.</param>
    /// <returns>The user id.</returns>
    public Task<long> AddUserAsync(string name, params string[] permissions) => Database.Insert<User>()
        .Columns(user => user.Name, user => user.Enabled, user => user.Permissions, user => user.CreatedAt)
        .Values(name, true, Json.WriteString(permissions), DateTime.UtcNow).ReturnID().ExecuteAsync();

    /// <summary>Adds an API key.</summary>
    /// <param name="userId">The owner.</param>
    /// <param name="permissions">The permissions.</param>
    /// <returns>The plaintext key.</returns>
    public async Task<string> AddKeyAsync(long userId, params string[] permissions) =>
        (await Services.GetRequiredService<IApiKeyService>().CreateApiKey(new ApiKeyParameters { UserId = userId, Permissions = permissions }, null)).PlaintextKey;

    /// <summary>Mints a browser token.</summary>
    /// <param name="userId">The user id of the token.</param>
    /// <param name="claims">Further claims of the issuer.</param>
    /// <returns>The token.</returns>
    public string Token(long userId, params Claim[] claims) => new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
        Authority, Audience, claims.Append(new Claim("userId", userId.ToString())), DateTime.UtcNow.AddSeconds(-5),
        DateTime.UtcNow.AddMinutes(5), new SigningCredentials(signingKey, SecurityAlgorithms.RsaSha256)));

    /// <summary>Sends a request.</summary>
    /// <param name="method">The verb.</param>
    /// <param name="url">The address.</param>
    /// <param name="bearer">The key or token, null for none.</param>
    /// <param name="body">The JSON body.</param>
    /// <returns>Status and text of the answer.</returns>
    public async Task<(HttpStatusCode Status, string Body)> SendAsync(HttpMethod method, string url, string? bearer, string? body = null) {
        using HttpRequestMessage request = new(method, url);
        if (bearer != null)
            request.Headers.Authorization = new("Bearer", bearer);
        if (body != null)
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await http.Send<HttpResponseMessage>(request, null);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    /// <summary>The address of the requests or of one of them.</summary>
    /// <param name="segments">Further segments.</param>
    /// <returns>The address.</returns>
    public static string Url(params string[] segments) =>
        segments.Aggregate(Rest.Path(TestSetup.BaseUrl, "api/script-requests"), (url, segment) => Rest.Path(url, segment));

    /// <summary>The body of a request to promote.</summary>
    /// <param name="subject">The subject of the answer.</param>
    /// <returns>The JSON body.</returns>
    public static string Promote(string? subject = null) => Json.WriteString(new ScriptRequestParameters {
        Script = "promote", Reason = "release", Subject = subject,
        Parameters = new() { ["repository"] = "owner/name", ["commit"] = Commit, ["target"] = "master" }
    });

    /// <summary>Stores a request.</summary>
    /// <param name="subject">The subject of the answer.</param>
    /// <param name="requesterId">Who asks, the agent by default.</param>
    /// <returns>The stored request.</returns>
    public Task<ScriptRequestDetails> RequestAsync(string? subject = null, long? requesterId = null) => Services
        .GetRequiredService<IScriptRequestService>()
        .CreateAsync(requesterId ?? AgentId, Json.Read<ScriptRequestParameters>(Promote(subject)));

    /// <summary>Fills the waiting requests with those of other requesters, fifteen each.</summary>
    /// <param name="count">How many requests.</param>
    /// <returns>Task to await.</returns>
    public async Task FillAsync(int count) {
        for (int i = 0; i < count; i++)
            await RequestAsync(requesterId: 1000 + i / 15);
    }

    /// <summary>Reads a request over HTTP as the releaser.</summary>
    /// <param name="id">The request.</param>
    /// <returns>The request with its content.</returns>
    public async Task<ScriptRequestDetails> ReadAsync(long id) {
        (HttpStatusCode status, string body) = await SendAsync(HttpMethod.Get, Url(id.ToString()), Token(ReleaserId));
        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
        return Json.Read<ScriptRequestDetails>(body);
    }

    /// <summary>Says Yes over HTTP.</summary>
    /// <param name="id">The request.</param>
    /// <param name="bearer">The key or token.</param>
    /// <param name="checksum">The checksum sent with it, no body without one.</param>
    /// <returns>Status and text of the answer.</returns>
    public Task<(HttpStatusCode Status, string Body)> ApproveAsync(long id, string bearer, string? checksum = null) =>
        SendAsync(HttpMethod.Post, Url(id.ToString(), "approval"), bearer,
            checksum == null ? null : Json.WriteString(new ScriptApproval { Checksum = checksum }));

    /// <summary>Waits until a request is stored with a state.</summary>
    /// <param name="id">The request.</param>
    /// <param name="state">The awaited state.</param>
    /// <returns>The row, whatever its state after ten seconds.</returns>
    public async Task<ScriptRequest> WaitForAsync(long id, ScriptRequestState state) {
        ScriptRequest row = await RowAsync(id);
        for (int attempt = 0; attempt < 500 && row.State != state; attempt++) {
            await Task.Delay(20);
            row = await RowAsync(id);
        }

        return row;
    }

    /// <summary>Waits until the runner was asked to run.</summary>
    /// <param name="count">The number of runs.</param>
    /// <returns>Task to await.</returns>
    public async Task WaitForRunsAsync(int count) {
        for (int attempt = 0; attempt < 500 && Runner.Runs.Count < count; attempt++)
            await Task.Delay(20);
        Assert.That(Runner.Runs.Count, Is.EqualTo(count));
    }

    /// <summary>Stops the host as a shutdown does.</summary>
    /// <returns>Task to await.</returns>
    public Task StopAsync() => host.StopAsync();

    /// <summary>Says No over HTTP.</summary>
    /// <param name="id">The request.</param>
    /// <param name="bearer">The key or token.</param>
    /// <returns>Status and text of the answer.</returns>
    public Task<(HttpStatusCode Status, string Body)> RefuseAsync(long id, string bearer) =>
        SendAsync(HttpMethod.Post, Url(id.ToString(), "refusal"), bearer, "{\"reason\":\"not today\"}");

    /// <summary>Withdraws over HTTP.</summary>
    /// <param name="id">The request.</param>
    /// <param name="bearer">The key or token.</param>
    /// <returns>Status and text of the answer.</returns>
    public Task<(HttpStatusCode Status, string Body)> WithdrawAsync(long id, string bearer) =>
        SendAsync(HttpMethod.Post, Url(id.ToString(), "withdrawal"), bearer);

    /// <summary>The stored row of a request.</summary>
    /// <param name="id">The request.</param>
    /// <returns>The row.</returns>
    public Task<ScriptRequest> RowAsync(long id) => Database.Load<ScriptRequest>().Where(row => row.Id == id).ExecuteEntityAsync();

    /// <summary>Moves the deadline of a request to now without waking the expiry worker.</summary>
    /// <param name="id">The request.</param>
    /// <returns>Task to await.</returns>
    public async Task MakeDueAsync(long id) {
        DateTime now = Clock.GetUtcNow().UtcDateTime;
        await Database.Update<ScriptRequest>().Set(row => row.ExpiresAt == now).Where(row => row.Id == id).ExecuteAsync();
    }

    /// <summary>The stored messages.</summary>
    /// <returns>The messages.</returns>
    public async Task<List<Message>> MessagesAsync() {
        List<Message> messages = [];
        await foreach (Message message in Database.Load<Message>().ExecuteEntitiesAsync())
            messages.Add(message);
        return messages;
    }

    /// <inheritdoc />
    public void Dispose() {
        host.StopAsync().GetAwaiter().GetResult();
        host.Dispose();
        rsa.Dispose();
        postgres?.Dispose();
    }
}
