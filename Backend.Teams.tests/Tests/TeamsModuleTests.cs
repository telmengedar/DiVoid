using Backend.Modules;
using Backend.tests.Fixtures;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Info;
using Pooshit.Ocelot.Schemas;

namespace Backend.tests.Tests;

/// <summary>Checks the Teams module contributes its tables only when it is enabled.</summary>
[TestFixture, Parallelizable]
public class TeamsModuleTests {
    static readonly string[] TeamsTables = [
        "teamsactivityobservation", "teamsapprovalrequest", "teamsattachmentcapture", "teamsattachmentchunk", "teamsfilechunk",
        "teamsfiletransfer", "teamsinboxmessage", "teamsmessageorigin", "teamsmessagereply", "teamsperson", "teamssend", "teamstarget"
    ];

    static async Task<string[]> CreatedTables(string? enabled) {
        using SqliteConnection connection = new("Data Source=:memory:");
        connection.Open();
        IEntityManager entities = new EntityManager(ClientFactory.Create(connection, new SQLiteInfo()));
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Teams:Enabled"] = enabled }).Build();
        using (Transaction transaction = entities.Transaction()) {
            await new TeamsModule().CreateSchemaAsync(new SchemaService(entities.DBClient), transaction, configuration);
            transaction.Commit();
        }
        return ListTables(connection);
    }

    static string[] ListTables(SqliteConnection connection) {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' ORDER BY name";
        List<string> tables = [];
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
            tables.Add(reader.GetString(0));
        return tables.ToArray();
    }

    /// <summary>Checks a disabled module creates none of its tables.</summary>
    /// <param name="enabled">The configured value of the enable switch, absent when null.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase(null), TestCase("false"), Parallelizable]
    public async Task CreateSchemaAsync_TeamsDisabled_ContributesNoTables(string? enabled) {
        Assert.That(await CreatedTables("true"), Is.Not.Empty, "the module must create tables when enabled, otherwise the empty result proves nothing");
        Assert.That(await CreatedTables(enabled), Is.Empty);
    }

    /// <summary>Checks an enabled module creates exactly its twelve tables.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task CreateSchemaAsync_TeamsEnabled_ContributesAllTwelveTables() {
        Assert.That(await CreatedTables("true"), Is.EqualTo(TeamsTables));
    }

    /// <summary>Checks the host's own composition path creates the module tables of a Teams-enabled instance.</summary>
    [Test, Parallelizable]
    public void Host_TeamsEnabled_CreatesModuleTablesAtStartup() {
        string database = Path.Combine(Path.GetTempPath(), "teams-host-" + Guid.NewGuid().ToString("N") + ".db3");
        try {
            using (WebApplicationFactory<Backend.Host.Program> factory = TestSetup.CreateTestFactory<Backend.Host.Program>(databasePath: database,
                configuration: new Dictionary<string, string?> {
                    ["Teams:Enabled"] = "true",
                    ["Auth:Enabled"] = "true",
                    ["Keycloak:Audience"] = "divoid-tests",
                    ["DIVOID_KEY_PEPPER"] = "teams-test-pepper-0000000000000000000000000",
                    ["AzureAd:ClientId"] = TeamsWebhookFixture.ClientId,
                    ["AzureAd:ClientCredentials:0:SourceType"] = "ClientSecret",
                    ["AzureAd:ClientCredentials:0:ClientSecret"] = "synthetic-fixture-secret"
                }))
                Assert.That(factory.Server, Is.Not.Null);
            using SqliteConnection connection = new("Data Source=" + database + ";Pooling=False");
            connection.Open();

            Assert.That(ListTables(connection), Does.Contain("node"), "the core schema must exist, otherwise the host never ran its schema step");
            Assert.That(ListTables(connection).Where(table => table.StartsWith("teams")), Is.EqualTo(TeamsTables));
        } finally {
            File.Delete(database);
        }
    }
}
