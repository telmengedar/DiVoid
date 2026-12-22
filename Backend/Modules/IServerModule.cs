using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Schemas;

namespace Backend.Modules;

/// <summary>
/// optional capability set which a host composes into the service
/// </summary>
public interface IServerModule {

    /// <summary>
    /// registers the services of the module
    /// </summary>
    /// <param name="services">service collection to add services to</param>
    /// <param name="configuration">application configuration</param>
    void ConfigureServices(IServiceCollection services, IConfiguration configuration);

    /// <summary>
    /// creates or updates the tables owned by the module
    /// </summary>
    /// <param name="schemas">schema service of the application database</param>
    /// <param name="transaction">transaction shared by all schema steps</param>
    /// <param name="configuration">application configuration</param>
    /// <returns>task to await</returns>
    Task CreateSchemaAsync(ISchemaService schemas, Transaction transaction, IConfiguration configuration);

    /// <summary>
    /// maps the endpoints of the module
    /// </summary>
    /// <param name="endpoints">route builder to add endpoints to</param>
    /// <param name="configuration">application configuration</param>
    void MapEndpoints(IEndpointRouteBuilder endpoints, IConfiguration configuration);
}
