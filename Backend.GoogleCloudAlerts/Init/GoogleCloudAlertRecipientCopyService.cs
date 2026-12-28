using System.Globalization;
using Backend.Services.GoogleCloudAlerts;
using Backend.Services.Settings;

namespace Backend.Init;

/// <summary>Copies the recipient from the application configuration into the setting while the setting is not set.</summary>
public sealed class GoogleCloudAlertRecipientCopyService(IConfiguration configuration, ISettingStore settings,
    GoogleCloudAlertRecipientSetting setting, ILogger<GoogleCloudAlertRecipientCopyService> logger) : IHostedService {
    const string RecipientKey = "GoogleCloudAlerts:RecipientId";
    const string TagKey = "GoogleCloudAlerts:Tag";

    /// <inheritdoc />
    public async Task StartAsync(CancellationToken cancellationToken) {
        string recipient = configuration[RecipientKey];
        string tag = configuration[TagKey];
        if (string.IsNullOrWhiteSpace(recipient) && string.IsNullOrWhiteSpace(tag) || await settings.IsSet(setting.Name))
            return;

        long.TryParse(recipient, NumberStyles.None, CultureInfo.InvariantCulture, out long userId);
        try {
            await settings.Set(setting.Name, new Dictionary<string, object> { ["userId"] = userId, ["tag"] = tag }, null);
            logger.LogInformation("event=alert.google-cloud.recipient.copied setting={Setting}", setting.Name);
        } catch (ArgumentException exception) {
            logger.LogError(exception, "event=alert.google-cloud.recipient.copy.refused recipientKey={RecipientKey} tagKey={TagKey}", RecipientKey, TagKey);
        }
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
