using System.Globalization;
using Backend.Extensions.Startup;

namespace Backend.Services.GoogleCloudAlerts;

/// <summary>Where the alerts of Google Cloud Monitoring are delivered.</summary>
public sealed class GoogleCloudAlertOptions {
    const string RecipientSetting = "GoogleCloudAlerts:RecipientId";
    const string TagSetting = "GoogleCloudAlerts:Tag";
    const int MaximumTagLength = 128;

    /// <summary>Validates the settings of the alert receiver.</summary>
    /// <param name="configuration">The application configuration.</param>
    public GoogleCloudAlertOptions(IConfiguration configuration) {
        if (!configuration.IsAuthEnabled())
            throw new InvalidOperationException($"{RecipientSetting} and {TagSetting} require Auth:Enabled=true, the alert address must not be open.");
        if (!long.TryParse(configuration[RecipientSetting], NumberStyles.None, CultureInfo.InvariantCulture, out long recipient) || recipient <= 0)
            throw new InvalidOperationException($"{RecipientSetting} must be the id of the user who receives the alerts.");

        string tag = configuration[TagSetting];
        if (string.IsNullOrEmpty(tag) || tag.Length > MaximumTagLength ||
            tag.Any(character => char.IsWhiteSpace(character) || char.IsControl(character) || "[],".Contains(character)))
            throw new InvalidOperationException($"{TagSetting} must be a tag of at most {MaximumTagLength} characters without blanks, commas or brackets.");

        RecipientId = recipient;
        Tag = tag;
    }

    /// <summary>The user who receives the alerts.</summary>
    public long RecipientId { get; }

    /// <summary>The tag the subject of an alert message starts with.</summary>
    public string Tag { get; }

    /// <summary>Whether any setting of the alert receiver is present.</summary>
    /// <param name="configuration">The application configuration.</param>
    /// <returns>True when the receiver is to be attached.</returns>
    public static bool Configured(IConfiguration configuration) =>
        !string.IsNullOrWhiteSpace(configuration[RecipientSetting]) || !string.IsNullOrWhiteSpace(configuration[TagSetting]);
}
