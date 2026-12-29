using Backend.Extensions.Startup;
using Backend.Models.Messages;
using Backend.Models.Teams;
using Backend.Services.ReplyChannels;
using Backend.Services.Settings;
using Backend.Services.Teams;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Schemas;

namespace Backend.Modules;

/// <summary>Attaches the Microsoft Teams channel adapter to the service when <c>Teams:Enabled</c> is set.</summary>
public sealed class TeamsModule : IServerModule {

    /// <inheritdoc />
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration) {
        if (!Enabled(configuration))
            return;
        services.AddSingleton(new TeamsRoutingOptions(configuration));
        services.AddSingleton<TeamsApprovalOptions>();
        services.AddTransient<TeamsSenderSetting>();
        services.AddTransient<Setting>(provider => provider.GetRequiredService<TeamsSenderSetting>());
        services.AddSingleton(TimeProvider.System);
        services.AddTransient<ITeamsGraphBindingService, TeamsGraphBindingService>();
        services.AddTransient<ITeamsIngestService, TeamsIngestService>();
        services.AddTransient<ITeamsActivityService, TeamsActivityService>();
        services.AddTransient<ITeamsReplyService, TeamsReplyService>();
        services.AddTransient<ITeamsSendService, TeamsSendService>();
        services.AddTransient<ITeamsFileTransferService, TeamsFileTransferService>();
        services.AddTransient<ITeamsDirectoryService, TeamsDirectoryService>();
        services.AddTransient<ITeamsApprovalService, TeamsApprovalService>();
        services.AddTransient<ITeamsRetentionService, TeamsRetentionService>();
        services.AddTransient<IMessageReplyChannel, TeamsReplyChannel>();
        services.AddTeamsWebhook(configuration);
        services.AddHostedService<TeamsAttachmentCaptureWorker>();
        services.AddMvcCore().AddApplicationPart(typeof(TeamsModule).Assembly);
    }

    /// <inheritdoc />
    public async Task CreateSchemaAsync(ISchemaService schemas, Transaction transaction, IConfiguration configuration) {
        if (!Enabled(configuration))
            return;
        await schemas.CreateOrUpdateSchema<TeamsMessageOrigin>(transaction);
        await schemas.CreateOrUpdateSchema<TeamsActivityObservation>(transaction);
        await schemas.CreateOrUpdateSchema<TeamsInboxMessage>(transaction);
        await schemas.CreateOrUpdateSchema<TeamsAttachmentCapture>(transaction);
        await schemas.CreateOrUpdateSchema<TeamsAttachmentChunk>(transaction);
        await schemas.CreateOrUpdateSchema<TeamsMessageReply>(transaction);
        await schemas.CreateOrUpdateSchema<TeamsTarget>(transaction);
        await schemas.CreateOrUpdateSchema<TeamsPerson>(transaction);
        await schemas.CreateOrUpdateSchema<TeamsSend>(transaction);
        await schemas.CreateOrUpdateSchema<TeamsFileTransfer>(transaction);
        await schemas.CreateOrUpdateSchema<TeamsFileChunk>(transaction);
        await schemas.CreateOrUpdateSchema<TeamsApprovalRequest>(transaction);
    }

    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints, IConfiguration configuration) {
        if (!Enabled(configuration))
            return;
        endpoints.MapTeamsWebhook(configuration);
        endpoints.MapTeamsApprovals();
    }

    static bool Enabled(IConfiguration configuration) => configuration.GetValue<bool>("Teams:Enabled");
}
