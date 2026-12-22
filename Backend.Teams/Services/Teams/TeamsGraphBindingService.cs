using System.Net;
using Backend.Errors.Exceptions;
using Backend.Services.ChannelBindings;
using Pooshit.Ocelot.Clients;

namespace Backend.Services.Teams;

/// <summary>Resolves one protected, cryptographically authorized graph binding per incoming message.</summary>
public sealed class TeamsGraphBindingService : ITeamsGraphBindingService {
    readonly IChannelRecipientBinding binding;
    readonly TeamsRoutingOptions options;
    readonly string secret;

    /// <summary>Creates the Teams view of the channel recipient binding.</summary>
    /// <param name="binding">The protected graph binding reader.</param>
    /// <param name="options">The trusted server bot identity.</param>
    /// <param name="configuration">The existing active bot credential source.</param>
    public TeamsGraphBindingService(IChannelRecipientBinding binding, TeamsRoutingOptions options, IConfiguration configuration) {
        this.binding = binding;
        this.options = options;
        secret = configuration["AzureAd:ClientCredentials:0:ClientSecret"] ?? "";
    }

    /// <inheritdoc />
    public async Task<(long RecipientId, string Tag)> ResolveAsync(Transaction transaction, CancellationToken cancellationToken) =>
        await binding.ResolveAsync("teams-bot-binding", options.BotAppId, "DiVoid/TeamsGraphBinding/v1", secret, transaction, cancellationToken)
        ?? throw new MessageReplyException(HttpStatusCode.ServiceUnavailable,
            "teams_binding_unavailable", "One safe, authorized Teams graph binding is required.");
}
