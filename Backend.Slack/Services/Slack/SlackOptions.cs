using Backend.Extensions.Startup;

namespace Backend.Services.Slack;

/// <summary>The server-controlled Slack app credentials and allowed senders.</summary>
public sealed class SlackOptions {
    /// <summary>Validates the settings of an enabled Slack module.</summary>
    /// <param name="configuration">The application configuration.</param>
    public SlackOptions(IConfiguration configuration) {
        if (!configuration.IsAuthEnabled())
            throw new InvalidOperationException("Slack:Enabled requires Auth:Enabled=true to preserve graph write authority.");
        SigningSecret = Required(configuration, "Slack:SigningSecret");
        BotToken = Required(configuration, "Slack:BotToken");
        AllowedSenderIds = Senders(configuration.GetSection("Slack:AllowedSenderIds"));
    }

    /// <summary>The secret which signs Slack requests and keys the binding proof.</summary>
    public string SigningSecret { get; }

    /// <summary>The bot token of the Web API calls.</summary>
    public string BotToken { get; }

    /// <summary>The users who may send freely and list people and conversations, nobody when empty.</summary>
    public IReadOnlySet<long> AllowedSenderIds { get; }

    static HashSet<long> Senders(IConfigurationSection section) {
        HashSet<long> senders = new();
        if (!string.IsNullOrEmpty(section.Value) ||
            section.GetChildren().Any(sender => !long.TryParse(sender.Value, out long id) || id <= 0 || !senders.Add(id)))
            throw new InvalidOperationException("Slack:AllowedSenderIds must be an array of positive unique user IDs.");
        return senders;
    }

    static string Required(IConfiguration configuration, string key) =>
        string.IsNullOrWhiteSpace(configuration[key])
            ? throw new InvalidOperationException($"{key} is required when Slack:Enabled=true.")
            : configuration[key];
}
