using Microsoft.Extensions.Configuration;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Backend.Init;
using Backend.Models.Messages;
using Backend.Models.Users;
using Backend.tests.Fixtures;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Info;
using Pooshit.Ocelot.Schemas;

namespace Backend.tests.Tests;

[TestFixture]
public class DatabaseModelServiceTests
{
    /// <summary>
    /// Verify the schema bootstrap creates all expected tables in a fresh database.
    /// </summary>
    [Test]
    public async Task StartAsync_FreshDatabase_CreatesAllTables()
    {
        using DatabaseFixture fixture = new();
        ISchemaService schema = new SchemaService(fixture.EntityManager.DBClient);

        // If the tables didn't exist we'd get exceptions when loading.  Instead we
        // verify by running a scalar count query against each table.
        long nodeCount = await fixture.EntityManager.Load<Backend.Models.Nodes.Node>(Pooshit.Ocelot.Tokens.DB.Count())
                                      .ExecuteScalarAsync<long>();
        long nodeTypeCount = await fixture.EntityManager.Load<Backend.Models.Nodes.NodeType>(Pooshit.Ocelot.Tokens.DB.Count())
                                          .ExecuteScalarAsync<long>();
        long nodeLinkCount = await fixture.EntityManager.Load<Backend.Models.Nodes.NodeLink>(Pooshit.Ocelot.Tokens.DB.Count())
                                          .ExecuteScalarAsync<long>();
        long apiKeyCount = await fixture.EntityManager.Load<Backend.Models.Auth.ApiKey>(Pooshit.Ocelot.Tokens.DB.Count())
                                        .ExecuteScalarAsync<long>();
        long userCount = await fixture.EntityManager.Load<User>(Pooshit.Ocelot.Tokens.DB.Count())
                                      .ExecuteScalarAsync<long>();
        long messageCount = await fixture.EntityManager.Load<Message>(Pooshit.Ocelot.Tokens.DB.Count())
                                         .ExecuteScalarAsync<long>();

        Assert.Multiple(() => {
            Assert.That(nodeCount, Is.EqualTo(0));
            Assert.That(nodeTypeCount, Is.EqualTo(0));
            Assert.That(nodeLinkCount, Is.EqualTo(0));
            Assert.That(apiKeyCount, Is.EqualTo(0));
            Assert.That(userCount, Is.EqualTo(0));
            Assert.That(messageCount, Is.EqualTo(0),
                "Message table must exist after schema bootstrap — a zero count confirms the table was created");
        });
    }

    /// <summary>
    /// A second StartAsync call on the same database must not throw (idempotent).
    /// </summary>
    [Test]
    public async Task StartAsync_CalledTwice_IsIdempotent()
    {
        using DatabaseFixture fixture = new();
        DatabaseModelService svc = new(fixture.EntityManager, NullLogger<DatabaseModelService>.Instance, [], new ConfigurationBuilder().Build());

        // First call is already done by the fixture; call a second time.
        Assert.DoesNotThrowAsync(() => svc.StartAsync(CancellationToken.None));
        await Task.CompletedTask; // keep async signature satisfied
    }

    /// <summary>
    /// A core-only boot creates exactly the core tables and no module table.
    /// </summary>
    [Test, Parallelizable]
    public async Task StartAsync_CoreOnlyBoot_CreatesOnlyCoreTables()
    {
        using SqliteConnection connection = new("Data Source=:memory:");
        connection.Open();
        IEntityManager entities = new EntityManager(ClientFactory.Create(connection, new SQLiteInfo()));
        DatabaseModelService svc = new(entities, NullLogger<DatabaseModelService>.Instance, [], new ConfigurationBuilder().Build());

        await svc.StartAsync(CancellationToken.None);

        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' ORDER BY name";
        List<string> tables = [];
        using (SqliteDataReader reader = command.ExecuteReader())
            while (reader.Read())
                tables.Add(reader.GetString(0));
        Assert.That(tables, Is.EqualTo(new[] { "apikey", "divoid_user", "importedlink", "importednode", "message", "metadata", "node", "nodehook", "nodelink", "nodetype", "organization" }));
    }
}
