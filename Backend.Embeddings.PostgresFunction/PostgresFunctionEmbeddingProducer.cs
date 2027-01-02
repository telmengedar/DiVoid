using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Npgsql;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Entities.Operations;
using Pooshit.Ocelot.Entities.Operations.Prepared;
using Pooshit.Ocelot.Info;
using Pooshit.Ocelot.Tokens;
using Pooshit.Ocelot.Tokens.Values;

namespace Backend.Services.Embeddings;

/// <summary>
/// produces vectors with the Postgres <c>embedding()</c> SQL function
/// </summary>
public class PostgresFunctionEmbeddingProducer(string connectionString, ILogger<PostgresFunctionEmbeddingProducer> logger) : IEmbeddingProducer {

    /// <summary>
    /// model identifier passed to <c>embedding()</c>
    /// </summary>
    public const string ModelId = "gemini-embedding-001";

    /// <summary>
    /// number of texts of one write or search which are embedded at the same time at most
    /// </summary>
    public const int MaxCallsPerRequest = 8;

    /// <summary>
    /// number of database connections all writes and searches together use at most to embed at the same time
    /// </summary>
    public const int MaxParallelConnections = 8;

    const int ConnectTimeoutSeconds = 1;

    readonly string aheadConnection = new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false, Timeout = ConnectTimeoutSeconds }.ConnectionString;
    readonly SemaphoreSlim connections = new(MaxParallelConnections);

    /// <inheritdoc />
    public string Model => ModelId;

    /// <inheritdoc />
    public ISqlToken Embed(string text, EmbeddingPurpose purpose) {
        ISqlToken embedding = DB.CustomFunction("embedding", DB.Constant(ModelId), DB.Constant(text));
        ISqlToken vector = DB.Value<object>(v => DB.Cast(embedding, CastType.Vector));
        return DB.CustomFunction("subvector", vector, DB.Constant(1), DB.Constant(EmbeddingExpression.Dimensions));
    }

    /// <inheritdoc />
    public async Task<ISqlToken[]> EmbedManyAsync(IReadOnlyList<string> texts, EmbeddingPurpose purpose, CancellationToken cancellationToken) {
        ISqlToken[] ahead = await EmbedAheadAsync(texts, purpose, cancellationToken);
        return ahead.Length > 0 ? ahead : texts.Select(text => Embed(text, purpose)).ToArray();
    }

    /// <inheritdoc />
    public Task<ISqlToken[]> EmbedWindowsAheadAsync(IReadOnlyList<string> windows, CancellationToken cancellationToken) {
        return EmbedAheadAsync(windows, EmbeddingPurpose.Document, cancellationToken);
    }

    /// <inheritdoc />
    public Task PrepareAsync(CancellationToken cancellationToken) {
        return Task.CompletedTask;
    }

    async Task<ISqlToken[]> EmbedAheadAsync(IReadOnlyList<string> texts, EmbeddingPurpose purpose, CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();

        int calls = 0;
        while (calls < Math.Min(MaxCallsPerRequest, texts.Count) && connections.Wait(0))
            calls++;

        try {
            if (calls < 2)
                return [];

            return await ComputeAhead(texts, purpose, calls, cancellationToken);
        }
        finally {
            if (calls > 0)
                connections.Release(calls);
        }
    }

    async Task<ISqlToken[]> ComputeAhead(IReadOnlyList<string> texts, EmbeddingPurpose purpose, int calls, CancellationToken cancellationToken) {
        NpgsqlConnection[] opened = (await Task.WhenAll(Enumerable.Range(0, calls).Select(_ => TryOpen()))).Where(connection => connection != null).ToArray();
        try {
            if (opened.Length < 2)
                return [];

            ConcurrentQueue<IDBClient> idle = new(opened.Select(connection => ClientFactory.Create(connection, new PostgreInfo())));
            string[] vectors = new string[texts.Count];
            ParallelOptions options = new() { MaxDegreeOfParallelism = opened.Length, CancellationToken = cancellationToken };
            await Parallel.ForEachAsync(Enumerable.Range(0, texts.Count), options, async (index, token) => {
                idle.TryDequeue(out IDBClient client);
                try {
                    vectors[index] = await ComputeVector(client, texts[index], purpose, token);
                }
                finally {
                    idle.Enqueue(client);
                }
            });
            return vectors.Select(Constant).ToArray();
        }
        finally {
            foreach (NpgsqlConnection connection in opened)
                await connection.DisposeAsync();
        }
    }

    async Task<NpgsqlConnection> TryOpen() {
        NpgsqlConnection connection = new(aheadConnection);
        try {
            await connection.OpenAsync();
            return connection;
        }
        catch (Exception exception) {
            logger.LogWarning(exception, "event=embedding.connection_unavailable");
            return null;
        }
    }

    async Task<string> ComputeVector(IDBClient client, string text, EmbeddingPurpose purpose, CancellationToken cancellationToken) {
        ISqlToken vector = Embed(text, purpose);
        PreparedLoadOperation query = new EntityManager(client).Load(DB.As(DB.Value<object>(v => DB.Cast(vector, CastType.Text)), "vector"))
                                                               .Prepare();
        return await client.ScalarAsync(null, query.CommandText, query.ConstantParameters, cancellationToken) as string;
    }

    static ISqlToken Constant(string vector) {
        return DB.Value<object>(v => DB.Cast(DB.Constant(vector), CastType.Vector));
    }
}
