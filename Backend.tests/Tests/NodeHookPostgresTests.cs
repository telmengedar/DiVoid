using Backend.Models.Messages;
using Backend.Models.Nodes;
using Backend.Models.Users;
using Backend.Services.Nodes;
using Backend.tests.Fixtures;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using System.Text;
using NUnit.Framework;
using Pooshit.AspNetCore.Services.Patches;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Schemas;
using Pooshit.Ocelot.Tokens;

namespace Backend.tests.Tests;

/// <summary>PostgreSQL hook schema, concurrency and transaction guards</summary>
[TestFixture]
public class NodeHookPostgresTests {
    static async Task<EmbeddingPostgresDatabase> CreateDatabase() {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("POSTGRES_CONNECTION"))) Assert.Ignore("POSTGRES_CONNECTION is required");
        EmbeddingPostgresDatabase database = new();
        await database.Start();
        return database;
    }

    static async Task<(long UserId, long NodeId)> Seed(IEntityManager db, INodeService service) {
        long userId = await db.Insert<User>().Columns(u => u.Name, u => u.Enabled, u => u.CreatedAt).Values("subscriber", true, DateTime.UtcNow).ReturnID().ExecuteAsync();
        long nodeId = (await service.CreateNode(new NodeDetails { Name = "watched", Status = "open" }, userId)).Id!.Value;
        return (userId, nodeId);
    }

    static Task<NodeHook> Register(INodeService service, long userId, long nodeId, string tag = "route") => service.RegisterHook(new NodeHook { NodeId = nodeId, UserId = userId, Tag = tag }, userId, false);

    static async Task<Message[]> Messages(IEntityManager db) {
        List<Message> messages = [];
        await foreach (Message message in db.Load<Message>().OrderBy(m => m.Id).ExecuteEntitiesAsync()) messages.Add(message);
        return messages.ToArray();
    }

    static async Task<string?> Attempt(Func<Task> action) {
        try {
            await action();
            return null;
        }
        catch (Exception exception) {
            Exception? current = exception;
            while (current != null) {
                if (current is PostgresException postgres && postgres.SqlState == "40001") return postgres.SqlState;
                current = current.InnerException;
            }
            throw;
        }
    }

    /// <summary>composite tuple is unique and case sensitive</summary>
    [Test]
    public async Task CompositeTuple_IsUniqueAndCaseSensitive() {
        using EmbeddingPostgresDatabase database = await CreateDatabase();
        IEntityManager db = database.Entities;
        using JwtAuthFixture host = new(db);
        INodeService service = host.Services.GetRequiredService<INodeService>();
        (long userId, long nodeId) = await Seed(db, service);
        await Register(service, userId, nodeId);
        await Register(service, userId, nodeId);
        await Register(service, userId, nodeId, "Route");
        Assert.That(await db.Load<NodeHook>(DB.Count()).ExecuteScalarAsync<long>(), Is.EqualTo(2));
        Assert.CatchAsync(async () => await db.Insert<NodeHook>().Columns(h => h.NodeId, h => h.UserId, h => h.Tag).Values(nodeId, userId, "route").ExecuteAsync());
        await service.Patch(nodeId, [new PatchOperation { Op = "replace", Path = "/status", Value = "closed" }], userId, false, default);
        Assert.That(await Messages(db), Has.Length.EqualTo(2));
    }

    /// <summary>concurrent status updates report actual serialized old and new</summary>
    [Test]
    public async Task ConcurrentStatusUpdates_ReportActualSerializedOldAndNew() {
        using EmbeddingPostgresDatabase database = await CreateDatabase();
        IEntityManager db = database.Entities;
        using JwtAuthFixture host = new(db);
        INodeService service = host.Services.GetRequiredService<INodeService>();
        (long userId, long nodeId) = await Seed(db, service);
        await Register(service, userId, nodeId);
        Task<string?>[] attempts = Enumerable.Range(0, 8).Select(index => Task.Run(() => Attempt(async () => {
            await service.Patch(nodeId, [new PatchOperation { Op = "replace", Path = "/status", Value = $"state-{index}" }], userId, false, default);
        }))).ToArray();
        string?[] outcomes = await Task.WhenAll(attempts);
        Message[] messages = await Messages(db);
        Assert.That(messages.Length, Is.EqualTo(outcomes.Count(result => result == null)));
        Assert.That(messages, Is.Not.Empty);
        string previous = "open";
        foreach (Message message in messages) {
            string line = message.Body.Split('\n').Single(part => part.StartsWith("Status changed:"));
            Assert.That(line, Does.StartWith($"Status changed: {previous} → "));
            previous = line.Split(" → ")[1];
        }
        Assert.That((await service.GetNodeById(nodeId, userId, false)).Status, Is.EqualTo(previous));
    }

    /// <summary>concurrent registration does not duplicate tuple</summary>
    [Test]
    public async Task ConcurrentRegistration_DoesNotDuplicateTuple() {
        using EmbeddingPostgresDatabase database = await CreateDatabase();
        IEntityManager db = database.Entities;
        using JwtAuthFixture host = new(db);
        INodeService service = host.Services.GetRequiredService<INodeService>();
        (long userId, long nodeId) = await Seed(db, service);
        Task<string?>[] attempts = Enumerable.Range(0, 8).Select(_ => Task.Run(() => Attempt(async () => { await Register(service, userId, nodeId); }))).ToArray();
        string?[] outcomes = await Task.WhenAll(attempts);
        Assert.That(outcomes.Any(result => result == null), Is.True);
        Assert.That(await db.Load<NodeHook>(DB.Count()).ExecuteScalarAsync<long>(), Is.EqualTo(1));
    }

    /// <summary>message failure rolls back status and prior messages</summary>
    [Test]
    public async Task MessageFailure_RollsBackStatusAndPriorMessages() {
        using EmbeddingPostgresDatabase database = await CreateDatabase();
        IEntityManager db = database.Entities;
        using JwtAuthFixture host = new(db);
        INodeService service = host.Services.GetRequiredService<INodeService>();
        (long userId, long nodeId) = await Seed(db, service);
        await Register(service, userId, nodeId);
        await Register(service, userId, nodeId, "second");
        await db.DBClient.NonQueryAsync("CREATE FUNCTION reject_hook() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN IF NEW.subject LIKE '[second]%' THEN RAISE EXCEPTION 'test failure'; END IF; RETURN NEW; END $$");
        await db.DBClient.NonQueryAsync("CREATE TRIGGER reject_message BEFORE INSERT ON message FOR EACH ROW EXECUTE FUNCTION reject_hook()");
        Assert.CatchAsync(async () => await service.Patch(nodeId, [new PatchOperation { Op = "replace", Path = "/status", Value = "closed" }], userId, false, default));
        Assert.That((await service.GetNodeById(nodeId, userId, false)).Status, Is.EqualTo("open"));
        Assert.That(await Messages(db), Is.Empty);
    }

    /// <summary>a status shortened for the notice keeps surrogate pairs whole</summary>
    [Test, Parallelizable]
    public async Task Patch_StatusCutInsideSurrogatePair_StoresStatusAndSendsNotice() {
        using EmbeddingPostgresDatabase database = await CreateDatabase();
        IEntityManager db = database.Entities;
        using JwtAuthFixture host = new(db);
        INodeService service = host.Services.GetRequiredService<INodeService>();
        (long userId, long nodeId) = await Seed(db, service);
        await Register(service, userId, nodeId);
        string status = new string('s', 126) + "\U0001F600tail";
        await service.Patch(nodeId, [new PatchOperation { Op = "replace", Path = "/status", Value = status }], userId, false, default);
        Assert.That((await service.GetNodeById(nodeId, userId, false)).Status, Is.EqualTo(status));
        Assert.That((await Messages(db)).Single().Body, Does.Contain($"Status changed: open → {new string('s', 126)}…"));
    }

    /// <summary>delete racing link has no dangling edge or lost committed notice</summary>
    [Test]
    public async Task DeleteRacingLink_HasNoDanglingEdgeOrLostCommittedNotice() {
        using EmbeddingPostgresDatabase database = await CreateDatabase();
        IEntityManager db = database.Entities;
        using JwtAuthFixture host = new(db);
        INodeService service = host.Services.GetRequiredService<INodeService>();
        (long userId, long nodeId) = await Seed(db, service);
        long neighborId = (await service.CreateNode(new NodeDetails { Name = "neighbor" }, userId)).Id!.Value;
        await service.RegisterHook(new NodeHook { NodeId = neighborId, UserId = userId, Tag = "neighbor" }, userId, false);
        Task<string?> link = Task.Run(() => Attempt(async () => {
            try {
                await service.LinkNodes(neighborId, nodeId, userId, false);
            }
            catch (Pooshit.AspNetCore.Services.Errors.Exceptions.NotFoundException<Node>) {
            }
        }));
        string? deleteOutcome = await Attempt(() => service.Delete(nodeId, userId, false));
        await link;
        if (deleteOutcome != null) await service.Delete(nodeId, userId, false);
        Assert.That(await db.Load<NodeLink>(DB.Count()).ExecuteScalarAsync<long>(), Is.Zero);
        Message[] messages = await Messages(db);
        Assert.That(messages.Count(m => m.Body.Contains("Link added")), Is.EqualTo(messages.Count(m => m.Body.Contains("Link removed"))));
        Assert.That(await db.Load<Node>(DB.Count()).Where(n => n.Id == nodeId).ExecuteScalarAsync<long>(), Is.Zero);
    }

    /// <summary>register remove races with mutation has commit ordered delivery</summary>
    [Test]
    public async Task RegisterRemove_RacesWithMutation_HasCommitOrderedDelivery() {
        using EmbeddingPostgresDatabase database = await CreateDatabase();
        IEntityManager db = database.Entities;
        using JwtAuthFixture host = new(db);
        INodeService service = host.Services.GetRequiredService<INodeService>();
        (long userId, long nodeId) = await Seed(db, service);
        await db.DBClient.NonQueryAsync("CREATE TABLE expected_hook_delivery (expected bigint NOT NULL)");
        await db.DBClient.NonQueryAsync($"CREATE FUNCTION observe_hook_delivery() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN INSERT INTO expected_hook_delivery SELECT count(*) FROM nodehook WHERE nodeid=NEW.id AND userid={userId}; RETURN NEW; END $$");
        await db.DBClient.NonQueryAsync("CREATE TRIGGER observe_status AFTER UPDATE ON node FOR EACH ROW WHEN (OLD.status IS DISTINCT FROM NEW.status) EXECUTE FUNCTION observe_hook_delivery()");
        NodeHook hook = new() { NodeId = nodeId, UserId = userId, Tag = "route" };
        for (int index = 0; index < 8; index++) {
            bool remove = index % 2 != 0;
            if (remove) await Register(service, userId, nodeId);
            else await service.DeleteHook(hook, userId, false);
            Task<string?> subscription = Task.Run(() => Attempt(async () => {
                if (remove) await service.DeleteHook(hook, userId, false);
                else await Register(service, userId, nodeId);
            }));
            string state = $"state-{index}";
            string? mutation = await Attempt(async () => {
                await service.Patch(nodeId, [new PatchOperation { Op = "replace", Path = "/status", Value = state }], userId, false, default);
            });
            await subscription;
            if (mutation != null)
                await service.Patch(nodeId, [new PatchOperation { Op = "replace", Path = "/status", Value = state }], userId, false, default);
        }
        long expected = database.Scalar<long>("SELECT COALESCE(sum(expected), 0)::bigint FROM expected_hook_delivery");
        Assert.That((await Messages(db)).LongLength, Is.EqualTo(expected));
        Assert.That(database.Scalar<long>("SELECT count(*) FROM expected_hook_delivery"), Is.EqualTo(8));
    }

    /// <summary>existing hook rows gain all events and a status filter then ignores content writes</summary>
    [Test]
    public async Task CreateOrUpdateSchema_ExistingHookRows_GainEventsAllAndFilterSelects() {
        using EmbeddingPostgresDatabase database = await CreateDatabase();
        IEntityManager db = database.Entities;
        using JwtAuthFixture host = new(db);
        INodeService service = host.Services.GetRequiredService<INodeService>();
        (long userId, long nodeId) = await Seed(db, service);
        await db.DBClient.NonQueryAsync("DROP TABLE nodehook");
        await db.DBClient.NonQueryAsync("CREATE TABLE nodehook (nodeid bigint NOT NULL, userid bigint NOT NULL, tag character varying(128) NOT NULL)");
        await db.DBClient.NonQueryAsync($"INSERT INTO nodehook (nodeid, userid, tag) VALUES ({nodeId}, {userId}, 'old')");
        using (Transaction transaction = db.Transaction()) {
            await new SchemaService(db.DBClient).CreateOrUpdateSchema<NodeHook>(transaction);
            transaction.Commit();
        }
        Assert.That((await db.Load<NodeHook>().ExecuteEntityAsync()).Events, Is.EqualTo(NodeHookEvents.All));
        await service.RegisterHook(new NodeHook { NodeId = nodeId, UserId = userId, Tag = "old", Events = NodeHookEvents.Status }, userId, false);
        using MemoryStream data = new(Encoding.UTF8.GetBytes("body"));
        await service.UploadContent(nodeId, "text/plain", data, userId, false);
        Assert.That(await Messages(db), Is.Empty);
        await service.Patch(nodeId, [new PatchOperation { Op = "replace", Path = "/status", Value = "closed" }], userId, false, default);
        Assert.That(await Messages(db), Has.Length.EqualTo(1));
    }
}
