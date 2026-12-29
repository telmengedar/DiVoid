using Backend.Cli;
using Backend.Models.Nodes;
using Backend.Services.Embeddings;
using Backend.Services.ChangeStreams;
using Backend.Services.Nodes;
using Backend.Services.Transactions;
using Backend.tests.Fixtures;
using Npgsql;
using NUnit.Framework;

namespace Backend.tests.Tests;

/// <summary>
/// manual-lane Postgres test of the backfill verb reaching the producer of a module through the module services
/// </summary>
[TestFixture, NonParallelizable]
[Description("Console streams and environment variables are process-wide, so this fixture must not overlap other tests.")]
public class CliBackfillModuleProducerPostgresManualTests {

    static (string Name, string Value)[] Environment(EmbeddingPostgresDatabase database, string producer) {
        NpgsqlConnectionStringBuilder connection = new(database.ConnectionString);
        return [
            ("Database__Type", "PostgreSQL"),
            ("Database__Host", connection.Host!),
            ("Database__Port", connection.Port.ToString()),
            ("Database__Instance", connection.Database!),
            ("Database__User", connection.Username!),
            ("Database__Password", connection.Password ?? string.Empty),
            ("Embedding__Producer", producer)
        ];
    }

    static async Task<long> SeedNode(EmbeddingPostgresDatabase database) {
        await database.Start();
        NodeService service = new(database.Entities, new EmbeddingCapability(false), new UnitOfWorkRunner(database.Entities, new ChangeHub(), []));
        return (await service.CreateNode(new NodeDetails { Type = "documentation", Name = "backfilled node" }, callerId: 0)).Id!.Value;
    }

    [Test]
    [Explicit("Manual Postgres test - requires POSTGRES_CONNECTION to a superuser connection with the pgvector extension available.")]
    [Category("PostgresManual")]
    [Description("The backfill verb embeds a node through the producer a module registered.")]
    public async Task RunAsync_BackfillWithProducerModule_EmbedsThroughModuleProducer() {
        using EmbeddingPostgresDatabase database = new();
        long id = await SeedNode(database);
        Assert.That(database.Scalar<bool>("SELECT embedding IS NULL FROM node WHERE id = @id", ("id", id)), Is.True, "the node must start without a vector, otherwise the backfill proves nothing");
        RecordingModule module = new(new StubFunctionEmbeddingProducer());

        CliResult result = await CliInProcess.RunAsync(() => CliDispatcher.RunAsync(["backfill-embeddings"], module), Environment(database, "Stub"));

        Assert.Multiple(() => {
            Assert.That(result.ExitCode, Is.Zero, result.StdErr);
            Assert.That(database.Scalar<bool>("SELECT embedding IS NOT NULL FROM node WHERE id = @id", ("id", id)), Is.True);
        });
    }

    [Test]
    [Explicit("Manual Postgres test - requires POSTGRES_CONNECTION to a superuser connection with the pgvector extension available.")]
    [Category("PostgresManual")]
    [Description("The backfill verb exits with 1 naming a producer value which no registered producer claims, and embeds nothing.")]
    public async Task RunAsync_BackfillWithUnclaimedProducer_ExitsOneNamingValue() {
        using EmbeddingPostgresDatabase database = new();
        long id = await SeedNode(database);

        CliResult result = await CliInProcess.RunAsync(() => CliDispatcher.RunAsync(["backfill-embeddings"], new RecordingModule()), Environment(database, "Ollama"));

        Assert.Multiple(() => {
            Assert.That(result.ExitCode, Is.EqualTo(1));
            Assert.That(result.StdErr, Does.Contain("Ollama"));
            Assert.That(database.Scalar<bool>("SELECT embedding IS NULL FROM node WHERE id = @id", ("id", id)), Is.True);
        });
    }

    [Test]
    [Explicit("Manual Postgres test - requires POSTGRES_CONNECTION to a superuser connection with the pgvector extension available.")]
    [Category("PostgresManual")]
    [Description("The backfill verb exits with 1 naming the missing producer when the entry carries no producer module, and embeds nothing.")]
    public async Task RunAsync_BackfillVectorStoreWithoutProducer_ExitsOneNamingCause() {
        using EmbeddingPostgresDatabase database = new();
        long id = await SeedNode(database);

        CliResult result = await CliInProcess.RunAsync(() => CliDispatcher.RunAsync(["backfill-embeddings"]), Environment(database, string.Empty));

        Assert.Multiple(() => {
            Assert.That(result.ExitCode, Is.EqualTo(1));
            Assert.That(result.StdErr, Does.Contain("no embedding producer is active"));
            Assert.That(database.Scalar<bool>("SELECT embedding IS NULL FROM node WHERE id = @id", ("id", id)), Is.True);
        });
    }
}
