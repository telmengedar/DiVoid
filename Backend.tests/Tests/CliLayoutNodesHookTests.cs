using Microsoft.Extensions.Configuration;
using Backend.Init;
using Backend.Models.Messages;
using Backend.Models.Nodes;
using Backend.Models.Users;
using Backend.Services.Embeddings;
using Backend.Services.ChangeStreams;
using Backend.Services.Nodes;
using Backend.Services.Transactions;
using Backend.tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Info;

namespace Backend.tests.Tests;

/// <summary>Runs the built backend executable with the layout-nodes verb and checks node hooks fire from the CLI host.</summary>
[TestFixture, Parallelizable]
public class CliLayoutNodesHookTests {

    /// <summary>a CLI layout run that positions a hooked node writes the hook message</summary>
    [Test, Parallelizable]
    public async Task LayoutNodes_HookedUnpositionedNode_WritesHookMessage() {
        string database = Path.Combine(Path.GetTempPath(), $"layout-hook-cli-{Guid.NewGuid():N}.db3");

        try {
            (long userId, long nodeId) = await Seed(database);

            CliResult result = await CliProcess.RunAsync(["layout-nodes"], environment => {
                environment["Database__Type"] = "Sqlite";
                environment["Database__Source"] = database;
            });

            Assert.That(result.ExitCode, Is.Zero, result.StdErr);
            await using SqliteConnection connection = Open(database);
            IEntityManager entities = new EntityManager(ClientFactory.Create(connection, new SQLiteInfo()));
            Node node = await entities.Load<Node>(n => n.X, n => n.Y).Where(n => n.Id == nodeId).ExecuteEntityAsync();
            Assert.That(node.X != 0 || node.Y != 0, Is.True);
            List<Message> messages = [];
            await foreach (Message message in entities.Load<Message>().Where(m => m.RecipientId == userId).ExecuteEntitiesAsync())
                messages.Add(message);
            Assert.That(messages.Select(m => m.Subject), Is.EqualTo(new[] { $"[cli-layout] Node #{nodeId} changed" }));
            Assert.That(messages[0].Body, Does.Contain("Position changed"));
        } finally {
            File.Delete(database);
        }
    }

    static SqliteConnection Open(string database) {
        SqliteConnection connection = new($"Data Source={database};Pooling=False");
        connection.Open();
        return connection;
    }

    static async Task<(long UserId, long NodeId)> Seed(string database) {
        await using SqliteConnection connection = Open(database);
        IEntityManager entities = new EntityManager(ClientFactory.Create(connection, new SQLiteInfo()));
        await new DatabaseModelService(entities, NullLogger<DatabaseModelService>.Instance, [], new ConfigurationBuilder().Build()).StartAsync(CancellationToken.None);
        long userId = await entities.Insert<User>().Columns(u => u.Name, u => u.Enabled, u => u.Permissions, u => u.CreatedAt)
            .Values("layout-subscriber", true, "[\"read\",\"write\"]", DateTime.UtcNow).ReturnID().ExecuteAsync();
        NodeService nodes = new(entities, new EmbeddingCapability(false), new UnitOfWorkRunner(entities, new ChangeHub(), []));
        long nodeId = (await nodes.CreateNode(new NodeDetails { Name = "unpositioned" }, userId)).Id!.Value;
        await nodes.RegisterHook(new NodeHook { NodeId = nodeId, UserId = userId, Tag = "cli-layout" }, userId, false);
        return (userId, nodeId);
    }
}
