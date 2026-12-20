using Backend.Extensions.Startup;

namespace Backend.Services.Teams;

/// <summary>The server-controlled Teams transport identity and tenant policy.</summary>
public sealed class TeamsRoutingOptions {
    /// <summary>Validates transport settings and rejects competing legacy routing authority.</summary>
    /// <param name="configuration">The transport configuration.</param>
    public TeamsRoutingOptions(IConfiguration configuration) {
        BotAppId = Guid.TryParse(configuration["AzureAd:ClientId"], out Guid bot) ? bot.ToString("D") : configuration["AzureAd:ClientId"];
        Enabled = configuration.GetValue<bool>("Teams:Enabled");
        FederatedTokenFile = configuration["AZURE_FEDERATED_TOKEN_FILE"];
        if (Enabled && FederatedTokenFile != null && (string.IsNullOrWhiteSpace(FederatedTokenFile) || !Path.IsPathFullyQualified(FederatedTokenFile)))
            throw new InvalidOperationException("Teams file federation requires an absolute assertion file path.");
        foreach (string field in new[] { "Teams:Target:UserId", "Teams:Target:Tag", "Teams:BridgeUserId" })
            if (!string.IsNullOrEmpty(configuration[field]))
                throw new InvalidOperationException($"Remove legacy routing field {field}; Teams routing is configured in the graph.");
        if (Enabled && !configuration.GetValue("Auth:Enabled", true))
            throw new InvalidOperationException("Teams graph routing requires Auth:Enabled=true to preserve graph write authority.");
        IConfigurationSection senderSection = configuration.GetSection("Teams:AllowedSenderIds");
        if (senderSection.Value != null)
            throw new InvalidOperationException("Teams:AllowedSenderIds must be an array of positive unique user IDs.");
        IConfigurationSection[] senders = senderSection.GetChildren().ToArray();
        HashSet<long> allowed = new();
        foreach (IConfigurationSection sender in senders)
            if (!long.TryParse(sender.Value, out long id) || id <= 0 || !allowed.Add(id))
                throw new InvalidOperationException("Teams:AllowedSenderIds must contain positive unique user IDs.");
        AllowedSenderIds = senders.Length == 0 ? new HashSet<long> { 2 } : allowed;
        if (Enabled) {
            AllowedTenantIds = TeamsExtensions.AllowedTenants(configuration);
            CredentialTenant = TeamsExtensions.ResolveCredentialTenant(configuration);
        }
    }

    /// <summary>Whether the Teams transport is enabled.</summary>
    public bool Enabled { get; }

    internal string FederatedTokenFile { get; }

    /// <summary>The configured and normalized bot application identifier.</summary>
    public string BotAppId { get; }

    /// <summary>The explicitly permitted DiVoid free-send callers.</summary>
    public IReadOnlySet<long> AllowedSenderIds { get; }

    internal string CredentialTenant { get; }

    /// <summary>The optional activity-tenant restriction, independent of credential authority.</summary>
    public IReadOnlySet<Guid> AllowedTenantIds { get; } = new HashSet<Guid>();
}
