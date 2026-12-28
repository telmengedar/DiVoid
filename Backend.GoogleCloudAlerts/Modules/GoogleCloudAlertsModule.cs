using Backend.Extensions.Startup;
using Backend.Models.GoogleCloudAlerts;
using Backend.Services.GoogleCloudAlerts;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Schemas;

namespace Backend.Modules;

/// <summary>Attaches the receiver of Google Cloud Monitoring alerts when a recipient is configured.</summary>
public sealed class GoogleCloudAlertsModule : IServerModule {

    /// <inheritdoc />
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration) {
        if (!GoogleCloudAlertOptions.Configured(configuration))
            return;
        services.AddSingleton(new GoogleCloudAlertOptions(configuration));
        services.AddTransient<IGoogleCloudAlertService, GoogleCloudAlertService>();
    }

    /// <inheritdoc />
    public async Task CreateSchemaAsync(ISchemaService schemas, Transaction transaction, IConfiguration configuration) {
        if (!GoogleCloudAlertOptions.Configured(configuration))
            return;
        await schemas.CreateOrUpdateSchema<GoogleCloudIncident>(transaction);
    }

    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints, IConfiguration configuration) {
        if (!GoogleCloudAlertOptions.Configured(configuration))
            return;
        endpoints.MapGoogleCloudAlerts();
    }
}
