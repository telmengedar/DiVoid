using Backend.Services.Settings;
using Pooshit.Ocelot.Entities;

namespace Backend.Services.Teams;

/// <summary>The setting naming who may send freely to Teams; unset leaves it to the configured senders.</summary>
public sealed class TeamsSenderSetting(IEntityManager database) : UserIdListSetting(database) {
    /// <inheritdoc />
    public override string Name => "teams.allowed-senders";

    /// <inheritdoc />
    public override string Description => "Who may send freely to Teams: a list of user ids, an empty list allows nobody.";
}
