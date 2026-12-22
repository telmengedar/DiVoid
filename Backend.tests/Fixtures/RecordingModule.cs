using Backend.Modules;
using Backend.Services.Embeddings;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Schemas;

namespace Backend.tests.Fixtures;

/// <summary>
/// module which counts the calls of its members and registers the embedding producer it was given
/// </summary>
/// <param name="producer">producer registered by <see cref="ConfigureServices"/>, none when null</param>
public sealed class RecordingModule(IEmbeddingProducer? producer = null) : IServerModule {
    int serviceCalls;
    int schemaCalls;
    int endpointCalls;

    /// <summary>
    /// number of times the services were registered
    /// </summary>
    public int ServiceCalls => Volatile.Read(ref serviceCalls);

    /// <summary>
    /// number of times the schema step ran
    /// </summary>
    public int SchemaCalls => Volatile.Read(ref schemaCalls);

    /// <summary>
    /// number of times the endpoints were mapped
    /// </summary>
    public int EndpointCalls => Volatile.Read(ref endpointCalls);

    /// <inheritdoc />
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration) {
        Interlocked.Increment(ref serviceCalls);
        if (producer != null)
            services.AddSingleton(producer);
    }

    /// <inheritdoc />
    public Task CreateSchemaAsync(ISchemaService schemas, Transaction transaction, IConfiguration configuration) {
        Interlocked.Increment(ref schemaCalls);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints, IConfiguration configuration) {
        Interlocked.Increment(ref endpointCalls);
    }
}
