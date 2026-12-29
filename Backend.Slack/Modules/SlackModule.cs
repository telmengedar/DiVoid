using Backend.Extensions.Startup;
using Backend.Models.Slack;
using Backend.Services.ReplyChannels;
using Backend.Services.Settings;
using Backend.Services.Slack;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Pooshit.Http;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Schemas;

namespace Backend.Modules;

/// <summary>Attaches the Slack channel adapter to the service when <c>Slack:Enabled</c> is set.</summary>
public sealed class SlackModule : IServerModule {

    /// <inheritdoc />
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration) {
        if (!Enabled(configuration))
            return;
        services.AddSingleton(new SlackOptions(configuration));
        services.AddHttpClient(SlackWebApi.ClientName)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false })
            .RemoveAllLoggers();
        services.AddKeyedSingleton<IHttpService>(SlackWebApi.ClientName, (provider, _) =>
            new HttpService(provider.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler(SlackWebApi.ClientName)));
        services.AddSingleton<ISlackWebApi, SlackWebApi>();
        services.AddSingleton<ISlackIdentity, SlackIdentity>();
        services.AddTransient<SlackSenderSetting>();
        services.AddTransient<Setting>(provider => provider.GetRequiredService<SlackSenderSetting>());
        services.AddTransient<SlackPartnerChannelSetting>();
        services.AddTransient<Setting>(provider => provider.GetRequiredService<SlackPartnerChannelSetting>());
        services.AddTransient<ISlackPartnerChannels, SlackPartnerChannels>();
        services.AddTransient<ISlackIngestService, SlackIngestService>();
        services.AddTransient<ISlackInboxService, SlackInboxService>();
        services.AddTransient<ISlackRetentionService, SlackRetentionService>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddTransient<ISlackDeliveryService, SlackDeliveryService>();
        services.AddTransient<IMessageReplyChannel, SlackReplyChannel>();
        services.AddTransient<ISlackSendService, SlackSendService>();
        services.AddTransient<ISlackDirectoryService, SlackDirectoryService>();
        services.AddHostedService<SlackRetentionWorker>();
        services.AddMvcCore().AddApplicationPart(typeof(SlackModule).Assembly);
    }

    /// <inheritdoc />
    public async Task CreateSchemaAsync(ISchemaService schemas, Transaction transaction, IConfiguration configuration) {
        if (!Enabled(configuration))
            return;
        await schemas.CreateOrUpdateSchema<SlackInbound>(transaction);
        await schemas.CreateOrUpdateSchema<SlackDelivery>(transaction);
    }

    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints, IConfiguration configuration) {
        if (!Enabled(configuration))
            return;
        endpoints.MapSlackEvents();
        endpoints.MapSlackInteractions();
    }

    static bool Enabled(IConfiguration configuration) => configuration.GetValue<bool>("Slack:Enabled");
}
