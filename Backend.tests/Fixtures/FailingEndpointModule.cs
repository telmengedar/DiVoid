using Backend.Modules;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Schemas;

namespace Backend.tests.Fixtures;

/// <summary>A module whose only endpoint fails with an exception no handler is made for.</summary>
public sealed class FailingEndpointModule : IServerModule {

    /// <summary>The path of the failing endpoint.</summary>
    public const string Path = "/module/failing";

    /// <summary>The message of the exception the endpoint throws.</summary>
    public const string Secret = "module-internal-detail";

    /// <inheritdoc />
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration) { }

    /// <inheritdoc />
    public Task CreateSchemaAsync(ISchemaService schemas, Transaction transaction, IConfiguration configuration) => Task.CompletedTask;

    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints, IConfiguration configuration) =>
        endpoints.MapGet(Path, IResult () => throw new InvalidOperationException(Secret)).AllowAnonymous();
}
