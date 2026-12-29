using Backend.Extensions;
using Backend.Models;
using Backend.Models.Auth;
using Backend.Models.Messages;
using Backend.Models.Teams;
using Backend.Models.Nodes;
using System.Security.Cryptography;
using System.Text;
using Backend.Models.Users;
using Microsoft.Data.Sqlite;
using Npgsql;
using Pooshit.Json;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Info;
using Pooshit.Ocelot.Schemas;

namespace Backend.tests.Fixtures;

/// <summary>An isolated graph-and-message SQLite or PostgreSQL schema for Teams transport checks.</summary>
public sealed class TeamsRoutingDatabase : IDisposable {
    static readonly SemaphoreSlim postgresFixtures = new(1, 1);
    readonly string connectionString;
    readonly string? schema;
    readonly string? sqlitePath;

    TeamsRoutingDatabase(string connectionString, string? schema, string? sqlitePath, IEntityManager entities) {
        this.connectionString = connectionString;
        this.schema = schema;
        this.sqlitePath = sqlitePath;
        Entities = entities;
    }

    /// <summary>The isolated application entity manager.</summary>
    public IEntityManager Entities { get; }

    /// <summary>The initial protected graph binding.</summary>
    public long BindingId { get; private set; }

    /// <summary>The enabled original recipient.</summary>
    public long RecipientId { get; private set; }

    /// <summary>A disabled actor for negative authorization checks.</summary>
    public long BridgeId { get; private set; }

    /// <summary>An enabled unrelated administrator.</summary>
    public long OtherId { get; private set; }

    /// <summary>Creates a fresh schema and actor identities.</summary>
    /// <param name="postgres">Whether to use the explicitly supplied disposable PostgreSQL server.</param>
    /// <param name="observeSqliteConnection">Optional observer for SQLite connections created by this fixture.</param>
    /// <returns>The initialized isolated database.</returns>
    public static async Task<TeamsRoutingDatabase> CreateAsync(bool postgres, Action<SqliteConnection>? observeSqliteConnection = null) {
        string connectionString;
        string? schema = null;
        string? sqlitePath = null;
        IEntityManager entities;
        if (postgres) {
            string? supplied = Environment.GetEnvironmentVariable("POSTGRES_CONNECTION");
            if (string.IsNullOrEmpty(supplied))
                Assert.Ignore("POSTGRES_CONNECTION is required for the isolated Teams PostgreSQL checks.");
            await postgresFixtures.WaitAsync();
            schema = "teams_" + Guid.NewGuid().ToString("N");
            using NpgsqlConnection connection = new(supplied);
            await connection.OpenAsync();
            using NpgsqlCommand command = new($"CREATE SCHEMA {schema}", connection);
            await command.ExecuteNonQueryAsync();
            connectionString = new NpgsqlConnectionStringBuilder(supplied) { SearchPath = schema, ApplicationName = schema }.ConnectionString;
            entities = new EntityManager(ClientFactory.Create(() => new NpgsqlConnection(connectionString), new PostgreInfo(), true));
        } else {
            sqlitePath = Path.Combine(Path.GetTempPath(), "teams-routing-messages-" + Guid.NewGuid().ToString("N") + ".db3");
            connectionString = new SqliteConnectionStringBuilder { DataSource = sqlitePath }.ConnectionString;
            entities = new EntityManager(ClientFactory.Create(() => {
                SqliteConnection connection = new(connectionString);
                observeSqliteConnection?.Invoke(connection);
                return connection;
            }, new SQLiteInfo(), false, true));
        }
        TeamsRoutingDatabase database = new(connectionString, schema, sqlitePath, entities);
        try {
            using (Transaction? migration = postgres ? null : entities.Transaction()) {
                SchemaService schemas = new(entities.DBClient);
                await schemas.CreateOrUpdateSchema<Metadata>(migration);
                await schemas.CreateOrUpdateSchema<User>(migration);
                await schemas.CreateOrUpdateSchema<ApiKey>(migration);
                await schemas.CreateOrUpdateSchema<Message>(migration);
                await schemas.CreateOrUpdateSchema<TeamsMessageOrigin>(migration);
                await schemas.CreateOrUpdateSchema<TeamsActivityObservation>(migration);
                await schemas.CreateOrUpdateSchema<TeamsInboxMessage>(migration);
        await schemas.CreateOrUpdateSchema<TeamsAttachmentCapture>(migration);
        await schemas.CreateOrUpdateSchema<TeamsAttachmentChunk>(migration);
                await schemas.CreateOrUpdateSchema<TeamsMessageReply>(migration);
                await schemas.CreateOrUpdateSchema<TeamsTarget>(migration);
                await schemas.CreateOrUpdateSchema<TeamsPerson>(migration);
                await schemas.CreateOrUpdateSchema<TeamsSend>(migration);
        await schemas.CreateOrUpdateSchema<TeamsFileTransfer>(migration);
        await schemas.CreateOrUpdateSchema<TeamsFileChunk>(migration);
                await schemas.CreateOrUpdateSchema<TeamsApprovalRequest>(migration);
                await schemas.CreateOrUpdateSchema<NodeType>(migration);
                await schemas.CreateOrUpdateSchema<NodeHook>(migration);
                if (postgres)
                    entities.DBClient.NonQuery("CREATE TABLE node (id BIGSERIAL PRIMARY KEY, typeid BIGINT NOT NULL, name TEXT, contenttype TEXT, content BYTEA, substance TEXT, skipembedding BOOLEAN NOT NULL DEFAULT TRUE, status TEXT, severity INTEGER, refinement TEXT, x DOUBLE PRECISION NOT NULL DEFAULT 0, y DOUBLE PRECISION NOT NULL DEFAULT 0, ownerid BIGINT NOT NULL DEFAULT 0, access INTEGER NOT NULL DEFAULT 3, organizationid BIGINT, rootnodeid BIGINT, created TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP, lastupdate TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP)");
                else
                    await schemas.CreateOrUpdateSchema<Node>(migration);
                migration?.Commit();
            }
            database.RecipientId = await database.AddUserAsync(true, ["read", "write"]);
            database.BridgeId = await database.AddUserAsync(false, []);
            database.OtherId = await database.AddUserAsync(true, ["admin"]);
            database.BindingId = await database.AddBindingAsync(database.RecipientId, database.RecipientId, "divoid");
            return database;
        } catch {
            database.Dispose();
            throw;
        }
    }

    /// <summary>Creates a protected graph record with a node-bound synthetic credential proof.</summary>
    /// <param name="ownerId">The actual graph record owner.</param>
    /// <param name="recipientId">The selected enabled recipient.</param>
    /// <param name="tag">The receiving session tag.</param>
    /// <param name="secret">The synthetic active bot secret.</param>
    /// <returns>The new graph node identifier.</returns>
    public async Task<long> AddBindingAsync(long ownerId, long recipientId, string tag, string secret = "synthetic-fixture-secret") {
        long? typeId = await Entities.Load<NodeType>(type => type.Id).Where(type => type.Type == "teams-bot-binding").ExecuteScalarAsync<long?>();
        typeId ??= await Entities.Insert<NodeType>().Columns(type => type.Type).Values("teams-bot-binding").ReturnID().ExecuteAsync();
        long id = await Entities.Insert<Node>().Columns(node => node.TypeId, node => node.Name, node => node.OwnerId,
            node => node.Access, node => node.SkipEmbedding, node => node.Created, node => node.LastUpdate,
            node => node.X, node => node.Y)
            .Values(typeId.Value, TeamsWebhookFixture.ClientId, ownerId, NodeAccess.Read, true, DateTime.UtcNow, DateTime.UtcNow, 0d, 0d).ReturnID().ExecuteAsync();
        await SetBindingAsync(id, ownerId, recipientId, tag, secret);
        return id;
    }

    /// <summary>Updates the concrete fixture graph JSON using the independent bootstrap recipe.</summary>
    /// <param name="nodeId">The actual record identifier.</param>
    /// <param name="ownerId">The actual owner bound by the proof.</param>
    /// <param name="recipientId">The receiving identity.</param>
    /// <param name="tag">The receiving tag.</param>
    /// <param name="secret">The synthetic active secret.</param>
    /// <returns>The asynchronous graph write.</returns>
    public Task SetBindingAsync(long nodeId, long ownerId, long recipientId, string tag, string secret = "synthetic-fixture-secret") {
        string canonical = string.Join((char)10, new[] { "DiVoid/TeamsGraphBinding/v1", TeamsWebhookFixture.ClientId,
            nodeId.ToString(System.Globalization.CultureInfo.InvariantCulture), ownerId.ToString(System.Globalization.CultureInfo.InvariantCulture), "" });
        string proof = "hmac-sha256-v1:" + Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
        byte[] content = Encoding.UTF8.GetBytes(Json.WriteString(new Dictionary<string, object> { ["botId"] = TeamsWebhookFixture.ClientId, ["userId"] = recipientId, ["tag"] = tag, ["proof"] = proof }));
        return Entities.Update<Node>().Set(node => node.Content == content, node => node.ContentType == "application/json").Where(node => node.Id == nodeId).ExecuteAsync();
    }

    /// <summary>The name of the setting of the users who may send freely.</summary>
    public const string SenderSetting = "teams.allowed-senders";

    /// <summary>Stores the users who may send freely.</summary>
    /// <param name="userIds">The allowed users, nobody when empty.</param>
    /// <returns>The asynchronous write.</returns>
    public Task SetSendersAsync(params long[] userIds) => Entities.ReplaceMetadata(SenderSetting, Json.WriteString(userIds));

    /// <summary>Replaces the stored users inside a transaction.</summary>
    /// <param name="transaction">The transaction to write in.</param>
    /// <param name="userIds">The allowed users, nobody when empty.</param>
    /// <returns>The asynchronous write.</returns>
    public Task SetSendersAsync(Transaction transaction, params long[] userIds) {
        string stored = Json.WriteString(userIds);
        return Entities.Update<Metadata>().Set(row => row.Value == stored).Where(row => row.Name == SenderSetting)
            .ExecuteAsync(transaction);
    }

    /// <summary>Adds a text node of a type, readable by everyone and owned by the administrator.</summary>
    /// <param name="type">The node type.</param>
    /// <param name="content">The text content.</param>
    /// <returns>The asynchronous writes.</returns>
    public async Task AddNodeAsync(string type, string content) {
        long typeId = await Entities.Insert<NodeType>().Columns(row => row.Type).Values(type).ReturnID().ExecuteAsync();
        byte[] bytes = Encoding.UTF8.GetBytes(content);
        long id = await Entities.Insert<Node>().Columns(node => node.TypeId, node => node.Name, node => node.OwnerId,
            node => node.Access, node => node.SkipEmbedding, node => node.Created, node => node.LastUpdate, node => node.X, node => node.Y)
            .Values(typeId, type, OtherId, NodeAccess.Read, true, DateTime.UtcNow, DateTime.UtcNow, 0d, 0d).ReturnID().ExecuteAsync();
        await Entities.Update<Node>().Set(node => node.Content == bytes, node => node.ContentType == "text/markdown")
            .Where(node => node.Id == id).ExecuteAsync();
    }

    /// <summary>Creates an independent connection to this disposable PostgreSQL schema.</summary>
    /// <returns>The unopened fixture-owned connection.</returns>
    public NpgsqlConnection CreatePostgresConnection() => schema == null
        ? throw new InvalidOperationException("This fixture uses SQLite.") : new NpgsqlConnection(connectionString);

    /// <summary>Adds an explicitly configured actor to this isolated schema.</summary>
    /// <param name="enabled">Whether the actor is enabled.</param>
    /// <param name="permissions">The actor permissions.</param>
    /// <returns>The created actor identifier.</returns>
    public Task<long> AddUserAsync(bool enabled, string[] permissions) => Entities.Insert<User>()
        .Columns(user => user.Name, user => user.Enabled, user => user.Permissions, user => user.CreatedAt)
        .Values("routing-test-actor", enabled, Json.WriteString(permissions), DateTime.UtcNow)
        .ReturnID().ExecuteAsync();

    /// <inheritdoc />
    public void Dispose() {
        if (schema != null) {
            using NpgsqlConnection pool = new(connectionString);
            NpgsqlConnection.ClearPool(pool);
            using NpgsqlConnection connection = new(connectionString);
            connection.Open();
            using NpgsqlCommand command = new($"DROP SCHEMA IF EXISTS {schema} CASCADE", connection);
            command.ExecuteNonQuery();
            NpgsqlConnection.ClearPool(connection);
            postgresFixtures.Release();
        } else {
            using SqliteConnection pool = new(connectionString);
            SqliteConnection.ClearPool(pool);
            try {
                File.Delete(sqlitePath!);
            } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
            }
        }
    }
}
