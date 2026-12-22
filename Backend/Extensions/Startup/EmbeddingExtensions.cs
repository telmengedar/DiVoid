using Backend.Services.Embeddings;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Pooshit.Http;

namespace Backend.Extensions.Startup;

/// <summary>
/// extensions for registering the embedding services
/// </summary>
public static class EmbeddingExtensions {
    const string LocalProducer = "Local";
    const string DefaultModelPath = "models/embeddinggemma-2";
    static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(30);

    /// <summary>
    /// registers the embedding capability, enabled for every database type except SQLite, the Local producer when it is claimed and the model guard.
    /// the capability refuses to resolve on a vector database when two producers are registered or when <c>Embedding:Producer</c> is set and no producer is registered.
    /// </summary>
    /// <param name="services">service collection to add the embedding services to</param>
    /// <param name="configuration">app configuration</param>
    /// <returns>service collection for fluent chaining</returns>
    public static IServiceCollection AddEmbedding(this IServiceCollection services, IConfiguration configuration) {
        bool embeddingEnabled = configuration["Database:Type"] != "Sqlite";
        string producer = configuration["Embedding:Producer"];
        if (embeddingEnabled && (string.IsNullOrEmpty(producer) || producer.Equals(LocalProducer, StringComparison.OrdinalIgnoreCase)))
            AddLocalProducer(services, Path.GetFullPath(configuration["Embedding:ModelPath"] ?? DefaultModelPath));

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

    static void AddLocalProducer(IServiceCollection services, string modelDirectory) {
        services.TryAddSingleton<IHttpService>(_ => new HttpService { Timeout = DownloadTimeout });
        services.AddSingleton<IEmbeddingModelFiles>(provider => new EmbeddingModelFiles(provider.GetRequiredService<IHttpService>(), provider.GetRequiredService<ILogger<EmbeddingModelFiles>>(), modelDirectory, PinnedEmbeddingModel.Files));
        services.AddSingleton<ILocalEmbeddingModel>(_ => new LocalEmbeddingModel(modelDirectory));
        services.AddSingleton<IEmbeddingProducer, LocalEmbeddingProducer>();
    }
}
