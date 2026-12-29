using Backend.Services.Settings;
using Pooshit.Ocelot.Entities;

namespace Backend.Services.Slack;

/// <summary>The setting naming who may send freely to Slack; unset allows nobody.</summary>
public sealed class SlackSenderSetting(IEntityManager database) : UserIdListSetting(database) {
    /// <inheritdoc />
    public override string Name => "slack.allowed-senders";

    /// <inheritdoc />
    public override string Description => "Who may send freely to Slack: a list of user ids.";
}
