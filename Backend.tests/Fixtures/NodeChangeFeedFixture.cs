using Backend.Models.Auth;
using Backend.Models.Nodes;
using Backend.Models.Users;
using Backend.Services.Auth;
using Backend.Services.ChangeStreams;
using Backend.Services.NodeChanges;
using Backend.Services.Nodes;
using Backend.Services.Users;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Pooshit.AspNetCore.Services.Patches;
using Pooshit.Ocelot.Clients;
using Pooshit.Http;
using Pooshit.Http.Paths;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Info;

namespace Backend.tests.Fixtures;

/// <summary>An isolated real HTTP graph feed with independent SQLite or PostgreSQL connections.</summary>
public sealed class NodeChangeFeedFixture : IDisposable {
    readonly EmbeddingPostgresDatabase? postgres;
    readonly string? sqlitePath;
    readonly string? sqliteConnectionString;

    NodeChangeFeedFixture(EmbeddingPostgresDatabase? postgres, string? sqlitePath, string? sqliteConnectionString, IEntityManager database, NodeChangeReadProbe probe, bool authEnabled, Action<IServiceCollection>? configureServices) {
        this.postgres = postgres;
        this.sqlitePath = sqlitePath;
        this.sqliteConnectionString = sqliteConnectionString;
        Database = database;
        Probe = probe;
        Host = new JwtAuthFixture(database, configureServices, authEnabled);
    }

    /// <summary>The actual application host.</summary>
    public JwtAuthFixture Host { get; }

    /// <summary>The underlying database with independent connections.</summary>
    public IEntityManager Database { get; }

    /// <summary>The real provider read counter and registration barrier.</summary>
    public NodeChangeReadProbe Probe { get; }

    /// <summary>The authenticated original private owner, whose identifier differs from that of <see cref="Key"/>.</summary>
    public long OwnerId { get; private set; }

    /// <summary>The selected private direct-root anchor.</summary>
    public long RootId { get; private set; }

    /// <summary>The synthetic read/write credential for the owner.</summary>
    public ApiKeyDetails Key { get; private set; } = null!;

    /// <summary>The hub serving the change streams of the host.</summary>
    public ChangeHub Hub => Host.Services.GetRequiredService<ChangeHub>();

    /// <summary>The coverage both change streams announce on the selected provider.</summary>
    public string Coverage => postgres == null ? "this-process" : "postgres-database";

    /// <summary>The actual node producer.</summary>
    public INodeService Nodes => Host.Services.GetRequiredService<INodeService>();

    /// <summary>The actual key authority producer.</summary>
    public IApiKeyService Keys => Host.Services.GetRequiredService<IApiKeyService>();

    /// <summary>The actual user authority producer.</summary>
    public IUserService Users => Host.Services.GetRequiredService<IUserService>();

    /// <summary>Creates a file-backed rollback-journal or disposable PostgreSQL fixture.</summary>
    /// <param name="postgres">Whether PostgreSQL is required.</param>
    /// <param name="sharedCache">Whether SQLite uses its shared-cache provider mode.</param>
    /// <param name="authEnabled">Whether normal authentication is enabled.</param>
    /// <param name="configureServices">The optional real HTTP write instrumentation.</param>
    /// <param name="timeZone">The time zone of a PostgreSQL database which the host then reaches the way the service does.</param>
    /// <returns>The initialized isolated fixture.</returns>
    public static async Task<NodeChangeFeedFixture> CreateAsync(bool postgres = false, bool sharedCache = false, bool authEnabled = true, Action<IServiceCollection>? configureServices = null, string? timeZone = null) {
        EmbeddingPostgresDatabase? pg = null;
        string? path = null;
        string? connection = null;
        IEntityManager database;
        if (postgres) {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("POSTGRES_CONNECTION")))
                Assert.Ignore("POSTGRES_CONNECTION is required for the private graph-feed PostgreSQL fixture.");
            pg = new EmbeddingPostgresDatabase();
            await pg.Start();
            database = timeZone == null ? pg.Entities : pg.ServiceEntities(timeZone);
        } else {
            path = TestRunDirectory.DatabasePath("divoid_feed_" + Guid.NewGuid().ToString("N"));
            connection = new SqliteConnectionStringBuilder {
                DataSource = path, Cache = sharedCache ? SqliteCacheMode.Shared : SqliteCacheMode.Private, DefaultTimeout = 2
            }.ConnectionString;
            database = new EntityManager(ClientFactory.Create(() => new SqliteConnection(connection), new SQLiteInfo(), false, true));
            await database.DBClient.NonQueryAsync("PRAGMA journal_mode=DELETE");
        }
        (IDBClient client, NodeChangeReadProbe probe) = NodeChangeReadProbe.Wrap(database.DBClient);
        database = new EntityManager(client);
        NodeChangeFeedFixture fixture = new(pg, path, connection, database, probe, authEnabled, configureServices);
        await fixture.AddUserAsync();
        fixture.OwnerId = await fixture.AddUserAsync();
        fixture.RootId = (await fixture.Nodes.CreateNode(new NodeDetails { Name = "private-root-canary", Access = NodeAccess.None }, fixture.OwnerId)).Id!.Value;
        fixture.Key = await fixture.AddKeyAsync(fixture.OwnerId, ["read", "write"]);
        return fixture;
    }

    /// <summary>Adds an enabled fixture identity.</summary>
    /// <param name="permissions">The optional DB-user permissions.</param>
    /// <returns>The new user identifier.</returns>
    public Task<long> AddUserAsync(string permissions = "[]") => Database.Insert<User>()
        .Columns(user => user.Name, user => user.Enabled, user => user.Permissions, user => user.CreatedAt)
        .Values("fixture-user", true, permissions, DateTime.UtcNow).ReturnID().ExecuteAsync();

    /// <summary>Adds one synthetic API key.</summary>
    /// <param name="owner">The owning user.</param>
    /// <param name="permissions">The effective key permissions.</param>
    /// <returns>The new fixture credential.</returns>
    public Task<ApiKeyDetails> AddKeyAsync(long owner, string[] permissions) => Keys.CreateApiKey(new ApiKeyParameters { UserId = owner, Permissions = permissions }, null);

    /// <summary>Creates the required HTTP service for finite requests.</summary>
    /// <returns>The real host HTTP service.</returns>
    public IHttpService HttpService() => Host.HttpService();

    /// <summary>Provides the selected synthetic credential through the required token interface.</summary>
    /// <param name="key">The optional fixture key.</param>
    /// <returns>The finite-request authentication options.</returns>
    public HttpOptions Options(ApiKeyDetails? key = null) => new() { TokenProvider = new NodeChangeTokenProvider((key ?? Key).PlaintextKey) };

    /// <summary>Creates a direct private member.</summary>
    /// <param name="type">The exact member type.</param>
    /// <returns>The new node identifier.</returns>
    public async Task<long> MemberAsync(string type = "configuration") => (await Nodes.CreateNode(new NodeDetails {
        Name = "private-value-canary", Type = type, RootNodeId = RootId, Access = NodeAccess.None
    }, OwnerId)).Id!.Value;

    /// <summary>Waits until every change committed so far has reached the hub of the host.</summary>
    /// <returns>The asynchronous wait.</returns>
    public async Task SettleAsync() {
        if (postgres == null)
            return;
        long user = await AddUserAsync();
        ApiKeyDetails key = await AddKeyAsync(user, ["read"]);
        long root = (await Nodes.CreateNode(new NodeDetails { Name = "settle" }, user)).Id!.Value;
        QueryParameters selection = new("rootNodeId", root);
        selection.Add("id", root);
        await using NodeChangeFeedConnection sentinel = await NodeChangeFeedConnection.OpenAsync(Host, Rest.PathQuery(selection, TestSetup.BaseUrl, "api", "v1", "nodechanges"), key.PlaintextKey);
        Assert.That(await sentinel.Frame(), Does.StartWith("event:ready\n"));
        await Nodes.Patch(root, [new PatchOperation { Op = "replace", Path = "/name", Value = "settled" }], user, false, default);
        Assert.That(await sentinel.Frame(), Is.EqualTo("event:invalidate\ndata:{}"));
    }

    internal string PostgresConnection => postgres!.ConnectionString;

    internal T PostgresScalar<T>(string sql, params (string Name, object Value)[] parameters) => postgres!.Scalar<T>(sql, parameters);

    /// <inheritdoc />
    public void Dispose() {
        Host.Dispose();
        postgres?.Dispose();
        if (sqlitePath != null) {
            using (SqliteConnection pooled = new(sqliteConnectionString))
                SqliteConnection.ClearPool(pooled);
            File.Delete(sqlitePath);
        }
    }
}
