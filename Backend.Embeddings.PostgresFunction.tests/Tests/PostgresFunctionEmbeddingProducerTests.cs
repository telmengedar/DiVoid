using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Backend.Services.Embeddings;
using Backend.tests.Fixtures;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using NUnit.Framework;
using Pooshit.Ocelot.Entities.Operations.Prepared;
using Pooshit.Ocelot.Tokens;

namespace Backend.tests.Tests;

/// <summary>
/// pins that the several-texts request of the Postgres function producer yields the expressions of single requests
/// </summary>
[TestFixture, Parallelizable, Category("Unit")]
public class PostgresFunctionEmbeddingProducerTests {
    static PostgresFunctionEmbeddingProducer Producer(string connectionString = "Host=unused") => new(connectionString, NullLogger<PostgresFunctionEmbeddingProducer>.Instance);

    [Test, Parallelizable]
    [Description("Each text gets the expression a single request yields for it, in the order of the texts.")]
    public async Task EmbedManyAsync_SeveralTexts_ReturnsSingleRequestExpressionsInOrder() {
        string[] texts = ["alpha", "beta", "gamma"];

        ISqlToken[] expressions = await Producer().EmbedManyAsync(texts, EmbeddingPurpose.Query, CancellationToken.None);

        Assert.Multiple(() => {
            Assert.That(expressions, Has.Length.EqualTo(3));
            for (int i = 0; i < texts.Length; i++) {
                PreparedOperation expected = ExpressionPreparer.Prepare(Producer().Embed(texts[i], EmbeddingPurpose.Query));
                PreparedOperation actual = ExpressionPreparer.Prepare(expressions[i]);
                Assert.That(actual.CommandText, Is.EqualTo(expected.CommandText), texts[i]);
                Assert.That(actual.ConstantParameters, Is.EqualTo(expected.ConstantParameters), texts[i]);
            }
        });
    }

    [Test, Parallelizable]
    [Description("The producer names the gemini model.")]
    public void Model_Default_NamesGeminiModel() {
        Assert.Multiple(() => {
            Assert.That(Producer().Model, Is.EqualTo("gemini-embedding-001"));
            Assert.That(PostgresFunctionEmbeddingProducer.ModelId, Is.EqualTo("gemini-embedding-001"));
        });
    }

    [Test, Parallelizable]
    [Description("The expression of a text is the one the stub function producer of the core suites renders, so their SQL-shape cases describe this producer.")]
    public void Embed_Text_RendersSameSqlAsStubFunctionProducer() {
        PreparedOperation actual = ExpressionPreparer.Prepare(Producer().Embed("alpha", EmbeddingPurpose.Query));
        PreparedOperation stub = ExpressionPreparer.Prepare(new StubFunctionEmbeddingProducer().Embed("alpha", EmbeddingPurpose.Query));

        Assert.Multiple(() => {
            Assert.That(actual.CommandText, Does.Contain("embedding"));
            Assert.That(actual.CommandText, Is.EqualTo(stub.CommandText));
            Assert.That(actual.ConstantParameters, Is.EqualTo(stub.ConstantParameters));
        });
    }

    [Test, Parallelizable]
    [Description("A cancelled token stops the call before any expression is built.")]
    public void EmbedManyAsync_CancelledToken_Throws() {
        using CancellationTokenSource source = new();
        source.Cancel();

        Assert.ThrowsAsync<OperationCanceledException>(() => Producer().EmbedManyAsync(["a"], EmbeddingPurpose.Query, source.Token));
    }

    [Test, Parallelizable]
    [Description("A single window stays part of the write statement, so no call is made outside it.")]
    public async Task EmbedWindowsAheadAsync_SingleWindow_ReturnsNoVector() {
        ISqlToken[] vectors = await Producer().EmbedWindowsAheadAsync(["alpha"], CancellationToken.None);

        Assert.That(vectors, Is.Empty);
    }

    [Test, Parallelizable]
    [Description("A cancelled token stops the windows before anything is asked of the database.")]
    public void EmbedWindowsAheadAsync_CancelledToken_Throws() {
        using CancellationTokenSource source = new();
        source.Cancel();

        Assert.ThrowsAsync<OperationCanceledException>(() => Producer().EmbedWindowsAheadAsync(["a", "b"], source.Token));
    }

    [Test, Parallelizable]
    [Description("A database which does not answer new connections costs the write a short wait and leaves the windows to the write statement.")]
    public async Task EmbedWindowsAheadAsync_ConnectionsNotAnswered_ReturnsNoVectorAfterShortWait() {
        using TcpListener silent = new(IPAddress.Loopback, 0);
        silent.Start();
        int port = ((IPEndPoint) silent.LocalEndpoint).Port;
        Stopwatch watch = Stopwatch.StartNew();

        ISqlToken[] vectors = await Producer($"Host=127.0.0.1;Port={port};Username=u;Password=p;Database=d").EmbedWindowsAheadAsync(["a", "b"], CancellationToken.None);

        Assert.Multiple(() => {
            Assert.That(vectors, Is.Empty);
            Assert.That(silent.Pending(), Is.True, "a connection was asked for");
            Assert.That(watch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(8)));
        });
    }

    [Test, Parallelizable]
    [Description("A connection failing with an exception which is not of the database driver leaves the windows to the write statement.")]
    public async Task EmbedWindowsAheadAsync_ConnectionFailsOutsideTheDriver_ReturnsNoVector() {
        string unusablePath = "/" + new string('a', 200);
        using NpgsqlConnection direct = new($"Host={unusablePath};Username=u;Database=d;Pooling=false");
        Assert.That(Assert.CatchAsync(() => direct.OpenAsync()), Is.Not.InstanceOf<NpgsqlException>());

        ISqlToken[] vectors = await Producer($"Host={unusablePath};Username=u;Database=d").EmbedWindowsAheadAsync(["a", "b"], CancellationToken.None);

        Assert.That(vectors, Is.Empty);
    }
}
