#nullable enable
using Backend.Models.Nodes;
using Backend.Services.ChangeStreams;
using Backend.Services.Embeddings;
using Backend.Services.Guides;
using Backend.Services.Nodes;
using Backend.Services.Onboarding;
using Backend.Services.Transactions;
using Backend.tests.Fixtures;
using Microsoft.Extensions.Logging.Abstractions;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Tokens;

namespace Backend.tests.Tests;

/// <summary>
/// manual-lane Postgres test of the guide import with embeddings and with concurrent runs
/// </summary>
[TestFixture, Parallelizable]
public class GuideImportPostgresManualTests {

    static GuideImportService Service(IEntityManager database) {
        EmbeddingCapability capability = new(true, new HashedWordEmbeddingProducer());
        UnitOfWorkRunner units = new(database, new ChangeHub(), []);
        return new(database, units, new NodeService(database, capability, units), new OnboardingService(database), capability,
            new EmbeddingModelGuard(database, capability, NullLogger<EmbeddingModelGuard>.Instance), NullLogger<GuideImportService>.Instance);
    }

    [Test, Parallelizable]
    [Explicit("Manual Postgres test - requires POSTGRES_CONNECTION to a superuser connection with the pgvector extension available.")]
    [Category("PostgresManual")]
    public async Task RunAsync_WithProducer_EmbedsEveryGuide() {
        using EmbeddingPostgresDatabase database = new();
        await database.Start();

        await Service(database.Entities).RunAsync(GuideEnvironment.ShippedDirectory);

        Assert.Multiple(async () => {
            Assert.That(database.Scalar<long>("SELECT count(*) FROM node WHERE embedding IS NOT NULL"), Is.EqualTo(7));
            Assert.That(await database.Entities.Load<Node>(DB.Count()).ExecuteScalarAsync<long>(), Is.EqualTo(7));
        });
    }

    [Test, Parallelizable]
    [Explicit("Manual Postgres test - requires POSTGRES_CONNECTION to a superuser connection with the pgvector extension available.")]
    [Category("PostgresManual")]
    public async Task RunAsync_TwoImportsAtOnce_CreateOneSetOfGuides() {
        using EmbeddingPostgresDatabase database = new();
        await database.Start();

        await Task.WhenAll(
            Task.Run(() => Service(database.Entities).RunAsync(GuideEnvironment.ShippedDirectory)),
            Task.Run(() => Service(database.Entities).RunAsync(GuideEnvironment.ShippedDirectory)));

        Assert.That(await database.Entities.Load<Node>(DB.Count()).ExecuteScalarAsync<long>(), Is.EqualTo(7));
    }
}
