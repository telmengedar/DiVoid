using Backend.Extensions.Startup;
using Backend.Init;
using Backend.Models.GoogleCloudAlerts;
using Backend.Services.GoogleCloudAlerts;
using Backend.Services.Settings;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Schemas;

namespace Backend.Modules;

/// <summary>Attaches the receiver of Google Cloud Monitoring alerts and the setting naming its recipient.</summary>
public sealed class GoogleCloudAlertsModule : IServerModule {

    /// <inheritdoc />
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration) {
        services.AddTransient<GoogleCloudAlertRecipientSetting>();
        services.AddTransient<Setting>(provider => provider.GetRequiredService<GoogleCloudAlertRecipientSetting>());
        services.AddTransient<IGoogleCloudAlertService, GoogleCloudAlertService>();
        services.AddHostedService<GoogleCloudAlertRecipientCopyService>();
    }

    /// <inheritdoc />
    public Task CreateSchemaAsync(ISchemaService schemas, Transaction transaction, IConfiguration configuration) =>
        schemas.CreateOrUpdateSchema<GoogleCloudIncident>(transaction);

    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints, IConfiguration configuration) {
        if (configuration.IsAuthEnabled())
            endpoints.MapGoogleCloudAlerts();
    }
}
