using Backend.Extensions;
using Backend.Services.Settings;

namespace Backend.Services.Slack;

/// <summary>The setting naming the channels which are open for partners; unset opens none.</summary>
public sealed class SlackPartnerChannelSetting : Setting<string[]> {
    /// <inheritdoc />
    public override string Name => "slack.partner-channels";

    /// <inheritdoc />
    public override string Description => "The Slack channels which are open for partners: a list of channel ids.";

    /// <inheritdoc />
    protected override string[] Parse(object value) {
        if (value is not object[] given ||
            !given.All(item => item is string channel && channel.Length > 0 && !channel.HasBlankControlOrFormat()))
            throw new ArgumentException("The value must be a list of channel ids without blanks, control or format characters.");

        string[] channels = given.Cast<string>().ToArray();
        if (channels.Distinct(StringComparer.Ordinal).Count() != channels.Length)
            throw new ArgumentException("The list names a channel more than once.");

        return channels;
    }

    /// <inheritdoc />
    protected override Task Verify(string[] value) => Task.CompletedTask;
}
