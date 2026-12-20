using Backend.Models.Auth;
using Backend.Services.Auth;
using Backend.Services.NodeChanges;
using Backend.Services.Transactions;
using Backend.tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Info;

namespace Backend.tests.Tests;

/// <summary>
/// runs the built backend executable with the create-admin verb and checks exit code, output and database
/// </summary>
[TestFixture, Parallelizable]
public class CliCreateAdminSmokeTests {

    [Test, Parallelizable]
    public async Task CreateAdmin_MissingPepper_ExitsOneWithErrorAndWritesNoUser() {
        string database = Path.Combine(Path.GetTempPath(), $"create-admin-cli-{Guid.NewGuid():N}.db3");

        try {
            CliResult result = await CliProcess.RunAsync(["create-admin", "--name", "smoke-admin"], environment => {
                environment["Database__Type"] = "Sqlite";
                environment["Database__Source"] = database;
                environment["Auth__Enabled"] = "true";
                environment.Remove("DIVOID_KEY_PEPPER");
            });

            Assert.Multiple(() => {
                Assert.That(result.ExitCode, Is.EqualTo(1), result.StdErr);
                Assert.That(result.StdErr, Does.Contain("error: DIVOID_KEY_PEPPER"));
                Assert.That(result.StdErr, Does.Not.Contain("Unhandled exception"));
                Assert.That(result.StdErr, Does.Contain("event=cli.create-admin exitCode=1 reason=missing_pepper"));
                Assert.That(result.StdOut, Does.Not.Contain("Key (store now"));
                Assert.That(CountUsers(database), Is.Zero);
            });
        } finally {
            File.Delete(database);
        }
    }


    [Test, Parallelizable]
    public async Task CreateAdmin_WithPepper_PrintsAdminKeyOfTheOnlyUser() {
        string database = Path.Combine(Path.GetTempPath(), $"create-admin-cli-{Guid.NewGuid():N}.db3");

        try {
            CliResult result = await CliProcess.RunAsync(["create-admin", "--name", "smoke-admin"], environment => {
                environment["Database__Type"] = "Sqlite";
                environment["Database__Source"] = database;
                environment["DIVOID_KEY_PEPPER"] = JwtAuthFixture.TestPepper;
            });

            Assert.That(result.ExitCode, Is.Zero, result.StdErr);
            string key = result.StdOut.Split('\n').Single(line => line.StartsWith("Key (store now")).Split(": ")[1].Trim();
            ApiKeyDetails authenticated = await Authenticate(database, key);
            Assert.Multiple(() => {
                Assert.That(authenticated.Permissions, Is.EquivalentTo(new[] { "admin", "write", "read" }));
                Assert.That(result.StdOut, Does.Contain($"id={authenticated.UserId} name=smoke-admin"));
                Assert.That(CountUsers(database), Is.EqualTo(1));
            });
        } finally {
            File.Delete(database);
        }
    }

    static async Task<ApiKeyDetails> Authenticate(string database, string key) {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["DIVOID_KEY_PEPPER"] = JwtAuthFixture.TestPepper })
            .Build();
        await using SqliteConnection connection = new($"Data Source={database};Pooling=False");
        connection.Open();
        IEntityManager entities = new EntityManager(ClientFactory.Create(connection, new SQLiteInfo()));
        return await new ApiKeyService(entities, new KeyGenerator(), configuration, NullLogger<ApiKeyService>.Instance, new UnitOfWorkRunner(entities, new NodeChangeFeed(), [])).GetApiKey(key);
    }

    static long CountUsers(string database) {
        using SqliteConnection connection = new($"Data Source={database};Pooling=False");
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM divoid_user";
        return (long)command.ExecuteScalar()!;
    }
}
