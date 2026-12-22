using Backend.Services.Embeddings;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Pooshit.Http;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Schemas;

namespace Backend.Modules;

/// <summary>claims the unset <c>Embedding:Producer</c> and the value <c>Local</c> and supplies the producer running EmbeddingGemma 2 in process</summary>
public sealed class LocalEmbeddingModule : IServerModule {
    const string Producer = "Local";
    const string DefaultModelPath = "models/embeddinggemma-2";
    static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(30);

    /// <inheritdoc />
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration) {
        string producer = configuration["Embedding:Producer"];
        if (!string.IsNullOrEmpty(producer) && !Producer.Equals(producer, StringComparison.OrdinalIgnoreCase))
            return;

        string modelDirectory = Path.GetFullPath(configuration["Embedding:ModelPath"] ?? DefaultModelPath);
        services.TryAddSingleton<IHttpService>(_ => new HttpService { Timeout = DownloadTimeout });
        services.AddSingleton<IEmbeddingModelFiles>(provider => new EmbeddingModelFiles(provider.GetRequiredService<IHttpService>(), provider.GetRequiredService<ILogger<EmbeddingModelFiles>>(), modelDirectory, PinnedEmbeddingModel.Files));
        services.AddSingleton<ILocalEmbeddingModel>(_ => new LocalEmbeddingModel(modelDirectory));
        services.AddSingleton<IEmbeddingProducer, LocalEmbeddingProducer>();
    }

    /// <inheritdoc />
    public Task CreateSchemaAsync(ISchemaService schemas, Transaction transaction, IConfiguration configuration) => Task.CompletedTask;

    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints, IConfiguration configuration) { }
}
