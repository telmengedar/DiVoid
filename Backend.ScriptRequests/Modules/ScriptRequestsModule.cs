using Backend.Extensions.Startup;
using Backend.Models.ScriptRequests;
using Backend.Services.ScriptRequests;
using Backend.Services.Settings;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Schemas;

namespace Backend.Modules;

/// <summary>Attaches script requests: an agent asks to run a known script, a person decides.</summary>
public sealed class ScriptRequestsModule : IServerModule {

    /// <inheritdoc />
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration) {
        ScriptRequestOptions options = Options(configuration);
        if (Unavailable(configuration, options) != null)
            return;

        services.AddMvcCore().AddApplicationPart(typeof(ScriptRequestsModule).Assembly);
        services.AddSingleton(options);
        services.AddSingleton(new ScriptCatalog(Path.Combine(AppContext.BaseDirectory, "scripts")));
        services.TryAddSingleton(TimeProvider.System);
        services.AddTransient<ScriptRepositoriesSetting>();
        services.AddTransient<Setting>(provider => provider.GetRequiredService<ScriptRepositoriesSetting>());
        services.AddTransient<IScriptRequestService, ScriptRequestService>();
        services.AddHostedService<ScriptRequestExpiry>();
    }

    /// <inheritdoc />
    public Task CreateSchemaAsync(ISchemaService schemas, Transaction transaction, IConfiguration configuration) =>
        schemas.CreateOrUpdateSchema<ScriptRequest>(transaction);

    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints, IConfiguration configuration) {
        string reason = Unavailable(configuration, Options(configuration));
        if (reason != null)
            endpoints.ServiceProvider.GetRequiredService<ILogger<ScriptRequestsModule>>()
                .LogInformation("event=script-requests.off reason={Reason}", reason);
    }

    static ScriptRequestOptions Options(IConfiguration configuration) =>
        configuration.GetSection("Scripts").Get<ScriptRequestOptions>() ?? new ScriptRequestOptions();

    static string Unavailable(IConfiguration configuration, ScriptRequestOptions options) {
        if (!configuration.IsAuthEnabled())
            return "authentication_disabled";
        if (!configuration.IsJwtAuthorityConfigured())
            return "no_browser_login";
        return options.Releasers.All(id => id <= 0) ? "release_list_empty" : null;
    }
}
