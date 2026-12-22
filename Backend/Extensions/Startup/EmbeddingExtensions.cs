using Backend.Services.Embeddings;

namespace Backend.Extensions.Startup;

/// <summary>
/// extensions for registering the embedding services
/// </summary>
public static class EmbeddingExtensions {
    /// <summary>
    /// registers the embedding capability, enabled for every database type except SQLite, and the model guard.
    /// the capability refuses to resolve on a vector database when two producers are registered or when <c>Embedding:Producer</c> is set and no producer is registered.
    /// </summary>
    /// <param name="services">service collection to add the embedding services to</param>
    /// <param name="configuration">app configuration</param>
    /// <returns>service collection for fluent chaining</returns>
    public static IServiceCollection AddEmbedding(this IServiceCollection services, IConfiguration configuration) {
        bool embeddingEnabled = configuration["Database:Type"] != "Sqlite";
        string producer = configuration["Embedding:Producer"];
        services.AddSingleton<IEmbeddingCapability>(provider => CreateCapability(provider, embeddingEnabled, producer));
        services.AddTransient<IEmbeddingModelGuard, EmbeddingModelGuard>();
        return services;
    }

    static EmbeddingCapability CreateCapability(IServiceProvider provider, bool embeddingEnabled, string producer) {
        if (!embeddingEnabled)
            return new EmbeddingCapability(false);

        IEmbeddingProducer[] producers = provider.GetServices<IEmbeddingProducer>().ToArray();
        if (producers.Length > 1)
            throw new InvalidOperationException($"Embedding producers {string.Join(", ", producers.Select(p => p.GetType().Name))} are registered but exactly one may be active");
        if (producers.Length == 0 && !string.IsNullOrEmpty(producer))
            throw new InvalidOperationException($"Embedding:Producer '{producer}' is not claimed by any embedding producer");
        return new EmbeddingCapability(true, producers.SingleOrDefault());
    }
}
