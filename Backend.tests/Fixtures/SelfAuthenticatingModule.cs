using Backend.Auth;
using Backend.Modules;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Schemas;

namespace Backend.tests.Fixtures;

/// <summary>A module which maps one endpoint that authenticates its own callers and one that does not.</summary>
public sealed class SelfAuthenticatingModule : IServerModule {

    /// <summary>The path of the endpoint carrying the self-authenticating marker.</summary>
    public const string SelfAuthenticatingPath = "/module/selfauth";

    /// <summary>The path of the endpoint without the marker.</summary>
    public const string DefaultAuthenticationPath = "/module/defaultauth";

    /// <inheritdoc />
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration) { }

    /// <inheritdoc />
    public Task CreateSchemaAsync(ISchemaService schemas, Transaction transaction, IConfiguration configuration) => Task.CompletedTask;

    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints, IConfiguration configuration) {
        endpoints.MapGet(SelfAuthenticatingPath, () => "ran").AllowAnonymous().WithMetadata(new SelfAuthenticatingAttribute());
        endpoints.MapGet(DefaultAuthenticationPath, () => "ran").AllowAnonymous();
    }
}
