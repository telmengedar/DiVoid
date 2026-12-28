using Backend.Extensions.Startup;
using Backend.Services.Embeddings;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Schemas;

namespace Backend.Modules;

/// <summary>claims <c>Embedding:Producer</c> value <c>PostgresFunction</c> and supplies the producer calling the <c>embedding()</c> SQL function</summary>
public sealed class PostgresFunctionEmbeddingModule : IServerModule {
    const string Producer = "PostgresFunction";

    /// <inheritdoc />
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration) {
        if (Producer.Equals(configuration["Embedding:Producer"], StringComparison.OrdinalIgnoreCase))
            services.AddSingleton<IEmbeddingProducer>(provider => new PostgresFunctionEmbeddingProducer(configuration.PostgresConnectionString(), provider.GetRequiredService<ILogger<PostgresFunctionEmbeddingProducer>>()));
    }

    /// <inheritdoc />
    public Task CreateSchemaAsync(ISchemaService schemas, Transaction transaction, IConfiguration configuration) => Task.CompletedTask;

    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints, IConfiguration configuration) { }
}
