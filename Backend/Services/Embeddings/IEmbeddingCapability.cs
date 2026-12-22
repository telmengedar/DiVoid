namespace Backend.Services.Embeddings;

/// <summary>
/// tells whether semantic search is available on the active database and carries the registered embedding producer.
/// registered as a singleton at startup, derived from Database:Type configuration and the producer registration.
/// enabled only for Postgres deployments, the producer is null when none is registered.
/// </summary>
public interface IEmbeddingCapability {

    /// <summary>
    /// true when the active database is Postgres and stores vectors, whether or not a producer is active.
    /// false on SQLite (test fixture) — the embedding step is skipped entirely.
    /// </summary>
    bool IsEnabled { get; }

    /// <summary>
    /// the registered embedding producer, null when none is registered: semantic queries are refused and writes clear the vector they would have recomputed
    /// </summary>
    IEmbeddingProducer Producer { get; }
}
