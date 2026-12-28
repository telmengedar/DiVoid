using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Npgsql;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Entities.Operations;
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
    /// number of windows of one write which are embedded at the same time at most
    /// </summary>
    public const int MaxCallsPerWrite = 8;

    /// <summary>
    /// number of database connections all writes together use at most to embed windows at the same time
    /// </summary>
    public const int MaxParallelConnections = 8;

    const int ConnectTimeoutSeconds = 1;

    readonly string windowConnection = new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false, Timeout = ConnectTimeoutSeconds }.ConnectionString;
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
    public Task<ISqlToken[]> EmbedManyAsync(IReadOnlyList<string> texts, EmbeddingPurpose purpose, CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(texts.Select(text => Embed(text, purpose)).ToArray());
    }

    /// <inheritdoc />
    public async Task<ISqlToken[]> EmbedWindowsAheadAsync(IReadOnlyList<string> windows, CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();

        int calls = 0;
        while (calls < Math.Min(MaxCallsPerWrite, windows.Count) && connections.Wait(0))
            calls++;

        try {
            if (calls < 2)
                return [];

            return await ComputeAhead(windows, calls, cancellationToken);
        }
        finally {
            if (calls > 0)
                connections.Release(calls);
        }
    }

    /// <inheritdoc />
    public Task PrepareAsync(CancellationToken cancellationToken) {
        return Task.CompletedTask;
    }

    async Task<ISqlToken[]> ComputeAhead(IReadOnlyList<string> windows, int calls, CancellationToken cancellationToken) {
        NpgsqlConnection[] opened = (await Task.WhenAll(Enumerable.Range(0, calls).Select(_ => TryOpen()))).Where(connection => connection != null).ToArray();
        try {
            if (opened.Length < 2)
                return [];

            ConcurrentQueue<IEntityManager> idle = new(opened.Select(connection => new EntityManager(ClientFactory.Create(connection, new PostgreInfo()))));
            string[] vectors = new string[windows.Count];
            ParallelOptions options = new() { MaxDegreeOfParallelism = opened.Length, CancellationToken = cancellationToken };
            await Parallel.ForEachAsync(Enumerable.Range(0, windows.Count), options, async (index, _) => {
                idle.TryDequeue(out IEntityManager database);
                try {
                    vectors[index] = await ComputeVector(database, windows[index]);
                }
                finally {
                    idle.Enqueue(database);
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
        NpgsqlConnection connection = new(windowConnection);
        try {
            await connection.OpenAsync();
            return connection;
        }
        catch (Exception exception) {
            logger.LogWarning(exception, "event=embedding.window.connection_unavailable");
            return null;
        }
    }

    Task<string> ComputeVector(IEntityManager database, string window) {
        ISqlToken vector = Embed(window, EmbeddingPurpose.Document);
        return database.Load(DB.As(DB.Value<object>(v => DB.Cast(vector, CastType.Text)), "vector"))
                       .ExecuteScalarAsync<string>();
    }

    static ISqlToken Constant(string vector) {
        return DB.Value<object>(v => DB.Cast(DB.Constant(vector), CastType.Vector));
    }
}
