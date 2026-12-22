using Backend.Extensions.Startup;

namespace Backend.Services.Slack;

/// <summary>The server-controlled Slack app credentials and partner list owner.</summary>
public sealed class SlackOptions {
    /// <summary>Validates the settings of an enabled Slack module.</summary>
    /// <param name="configuration">The application configuration.</param>
    public SlackOptions(IConfiguration configuration) {
        if (!configuration.IsAuthEnabled())
            throw new InvalidOperationException("Slack:Enabled requires Auth:Enabled=true to preserve graph write authority.");
        SigningSecret = Required(configuration, "Slack:SigningSecret");
        BotToken = Required(configuration, "Slack:BotToken");
        string owner = configuration["Slack:PartnerListOwnerId"];
        if (string.IsNullOrWhiteSpace(owner))
            return;
        if (!long.TryParse(owner, out long ownerId) || ownerId <= 0)
            throw new InvalidOperationException("Slack:PartnerListOwnerId must be a positive user ID.");
        PartnerListOwnerId = ownerId;
    }

    /// <summary>The secret which signs Slack requests and keys the binding proof.</summary>
    public string SigningSecret { get; }

    /// <summary>The bot token of the Web API calls.</summary>
    public string BotToken { get; }

    /// <summary>The user whose node opens channels for partners, absent when no channel can be opened.</summary>
    public long? PartnerListOwnerId { get; }

    static string Required(IConfiguration configuration, string key) =>
        string.IsNullOrWhiteSpace(configuration[key])
            ? throw new InvalidOperationException($"{key} is required when Slack:Enabled=true.")
            : configuration[key];
}
