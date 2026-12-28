using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Backend.Extensions;
using Backend.Models;
using Backend.Models.Auth;
using Backend.Models.Messages;
using Backend.Models.Nodes;
using Backend.Models.Users;
using Backend.Modules;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Pooshit.Json;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Info;
using Pooshit.Ocelot.Schemas;

namespace Backend.tests.Fixtures;

/// <summary>An isolated SQLite or PostgreSQL schema with the tables Slack delivery touches.</summary>
public sealed class SlackDatabase : IDisposable {
    static readonly SemaphoreSlim postgresFixtures = new(1, 1);
    readonly string connectionString;
    readonly string? schema;

    SlackDatabase(string connectionString, string? schema, IEntityManager entities) {
        this.connectionString = connectionString;
        this.schema = schema;
        Entities = entities;
    }

    /// <summary>The isolated application entity manager.</summary>
    public IEntityManager Entities { get; }

    /// <summary>Creates a fresh schema.</summary>
    /// <param name="postgres">Whether to use the explicitly supplied disposable PostgreSQL server.</param>
    /// <returns>The initialized isolated database.</returns>
    public static async Task<SlackDatabase> CreateAsync(bool postgres) {
        string connectionString;
        string? schema = null;
        IEntityManager entities;
        if (postgres) {
            string? supplied = Environment.GetEnvironmentVariable("POSTGRES_CONNECTION");
            if (string.IsNullOrEmpty(supplied))
                Assert.Ignore("POSTGRES_CONNECTION is required for the isolated Slack PostgreSQL checks.");
            await postgresFixtures.WaitAsync();
            schema = "slack_" + Guid.NewGuid().ToString("N");
            using NpgsqlConnection connection = new(supplied);
            await connection.OpenAsync();
            using NpgsqlCommand command = new($"CREATE SCHEMA {schema}", connection);
            await command.ExecuteNonQueryAsync();
            connectionString = new NpgsqlConnectionStringBuilder(supplied) { SearchPath = schema, ApplicationName = schema }.ConnectionString;
            entities = new EntityManager(ClientFactory.Create(() => new NpgsqlConnection(connectionString), new PostgreInfo(), true));
        } else {
            connectionString = new SqliteConnectionStringBuilder {
                DataSource = TestRunDirectory.DatabasePath("slack-" + Guid.NewGuid().ToString("N"))
            }.ConnectionString;
            entities = new EntityManager(ClientFactory.Create(() => new SqliteConnection(connectionString), new SQLiteInfo(), false, true));
        }
        SlackDatabase database = new(connectionString, schema, entities);
        try {
            using Transaction? migration = postgres ? null : entities.Transaction();
            SchemaService schemas = new(entities.DBClient);
            await schemas.CreateOrUpdateSchema<Metadata>(migration);
            await schemas.CreateOrUpdateSchema<User>(migration);
            await schemas.CreateOrUpdateSchema<ApiKey>(migration);
            await schemas.CreateOrUpdateSchema<Message>(migration);
            await schemas.CreateOrUpdateSchema<NodeType>(migration);
            if (postgres)
                entities.DBClient.NonQuery("CREATE TABLE node (id BIGSERIAL PRIMARY KEY, typeid BIGINT NOT NULL, name TEXT, contenttype TEXT, content BYTEA, substance TEXT, skipembedding BOOLEAN NOT NULL DEFAULT TRUE, status TEXT, severity INTEGER, refinement TEXT, x DOUBLE PRECISION NOT NULL DEFAULT 0, y DOUBLE PRECISION NOT NULL DEFAULT 0, ownerid BIGINT NOT NULL DEFAULT 0, access INTEGER NOT NULL DEFAULT 3, organizationid BIGINT, rootnodeid BIGINT, created TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP, lastupdate TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP)");
            else
                await schemas.CreateOrUpdateSchema<Node>(migration);
            await new SlackModule().CreateSchemaAsync(schemas, migration,
                new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Slack:Enabled"] = "true" }).Build());
            migration?.Commit();
            return database;
        } catch {
            database.Dispose();
            throw;
        }
    }

    /// <summary>Adds an actor.</summary>
    /// <param name="permissions">The account permissions.</param>
    /// <returns>The actor identifier.</returns>
    public Task<long> AddUserAsync(params string[] permissions) => Entities.Insert<User>()
        .Columns(user => user.Name, user => user.Enabled, user => user.Permissions, user => user.CreatedAt)
        .Values("slack-test-actor", true, Json.WriteString(permissions), DateTime.UtcNow)
        .ReturnID().ExecuteAsync();

    /// <summary>Disables an actor.</summary>
    /// <param name="userId">The actor.</param>
    /// <returns>The asynchronous write.</returns>
    public Task DisableUserAsync(long userId) => Entities.Update<User>().Set(user => user.Enabled == false)
        .Where(user => user.Id == userId).ExecuteAsync();

    /// <summary>Adds an API key of an actor.</summary>
    /// <param name="userId">The key owner.</param>
    /// <param name="pepper">The server pepper.</param>
    /// <param name="permissions">The key permissions.</param>
    /// <returns>The plaintext bearer credential.</returns>
    public async Task<string> AddApiKeyAsync(long userId, string pepper, params string[] permissions) {
        string keyId = Guid.NewGuid().ToString("N")[..12];
        string key = keyId + ".synthetic-" + Guid.NewGuid().ToString("N");
        byte[] hash = HMACSHA256.HashData(Encoding.UTF8.GetBytes(pepper), Encoding.UTF8.GetBytes(key));
        await Entities.Insert<ApiKey>()
            .Columns(row => row.UserId, row => row.KeyId, row => row.KeyHash, row => row.Permissions, row => row.Enabled, row => row.CreatedAt)
            .Values(userId, keyId, hash, Json.WriteString(permissions), true, DateTime.UtcNow)
            .ExecuteAsync();
        return key;
    }

    /// <summary>Adds a graph node.</summary>
    /// <param name="type">The node type.</param>
    /// <param name="name">The node name.</param>
    /// <param name="ownerId">The owner.</param>
    /// <param name="access">The access of others.</param>
    /// <param name="content">The text content.</param>
    /// <param name="contentType">The content type.</param>
    /// <returns>The node identifier.</returns>
    public async Task<long> AddNodeAsync(string type, string name, long ownerId, NodeAccess access, string content, string contentType = "text/markdown") {
        long? typeId = await Entities.Load<NodeType>(row => row.Id).Where(row => row.Type == type).ExecuteScalarAsync<long?>();
        typeId ??= await Entities.Insert<NodeType>().Columns(row => row.Type).Values(type).ReturnID().ExecuteAsync();
        long id = await Entities.Insert<Node>().Columns(node => node.TypeId, node => node.Name, node => node.OwnerId,
            node => node.Access, node => node.SkipEmbedding, node => node.Created, node => node.LastUpdate, node => node.X, node => node.Y)
            .Values(typeId.Value, name, ownerId, access, true, DateTime.UtcNow, DateTime.UtcNow, 0d, 0d).ReturnID().ExecuteAsync();
        await SetContentAsync(id, content, contentType);
        return id;
    }

    /// <summary>Replaces the content of a node.</summary>
    /// <param name="nodeId">The node.</param>
    /// <param name="content">The text content.</param>
    /// <param name="contentType">The content type.</param>
    /// <returns>The asynchronous write.</returns>
    public Task SetContentAsync(long nodeId, string content, string contentType = "text/markdown") {
        byte[] bytes = Encoding.UTF8.GetBytes(content);
        return Entities.Update<Node>().Set(node => node.Content == bytes, node => node.ContentType == contentType)
            .Where(node => node.Id == nodeId).ExecuteAsync();
    }

    /// <summary>Stores text as a setting without any check.</summary>
    /// <param name="name">The name of the setting.</param>
    /// <param name="stored">The stored text.</param>
    /// <returns>The asynchronous write.</returns>
    public Task SetSettingAsync(string name, string stored) => Entities.ReplaceMetadata(name, stored);

    /// <summary>Adds the protected binding of a Slack app to a recipient.</summary>
    /// <param name="appId">The Slack app identifier.</param>
    /// <param name="ownerId">The binding owner.</param>
    /// <param name="recipientId">The receiving user.</param>
    /// <param name="secret">The signing secret keying the proof.</param>
    /// <returns>The asynchronous writes.</returns>
    public async Task AddBindingAsync(string appId, long ownerId, long recipientId, string secret) {
        long id = await AddNodeAsync("slack-app-binding", appId, ownerId, NodeAccess.Read, "{}", "application/json");
        string message = "DiVoid/SlackAppBinding/v1\n" + appId + "\n" + id.ToString(CultureInfo.InvariantCulture) + "\n" +
            ownerId.ToString(CultureInfo.InvariantCulture) + "\n";
        string proof = "hmac-sha256-v1:" + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(message)));
        await SetContentAsync(id, Json.WriteString(new Dictionary<string, object> {
            ["botId"] = appId, ["userId"] = recipientId, ["tag"] = "divoid", ["proof"] = proof
        }), "application/json");
    }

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
        }
    }
}
