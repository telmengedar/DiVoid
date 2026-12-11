using Backend.Services.Teams;
using Pooshit.Ocelot.Fields;

namespace Backend.Models.Teams;

/// <summary>Whitelists public Teams observation fields.</summary>
public sealed class TeamsTargetMapper : FieldMapper<TeamsTargetDetails, TeamsTarget> {
    /// <summary>Creates the public projection.</summary>
    public TeamsTargetMapper() : base(Mappings()) { }

    static IEnumerable<FieldMapping<TeamsTargetDetails>> Mappings() {
        yield return new FieldMapping<TeamsTargetDetails, string>("conversationid", row => row.ConversationId, (row, value) => row.ConversationId = value);
        yield return new FieldMapping<TeamsTargetDetails, string>("type", row => row.Type, (row, value) => row.Type = value);
        yield return new FieldMapping<TeamsTargetDetails, string>("teamid", row => row.TeamId, (row, value) => row.TeamId = value);
        yield return new FieldMapping<TeamsTargetDetails, string>("teamname", row => row.TeamName, (row, value) => row.TeamName = TeamsPublicText.Label(value));
        yield return new FieldMapping<TeamsTargetDetails, string>("channelid", row => row.ChannelId, (row, value) => row.ChannelId = value);
        yield return new FieldMapping<TeamsTargetDetails, string>("channelname", row => row.ChannelName, (row, value) => row.ChannelName = TeamsPublicText.Label(value));
        yield return new FieldMapping<TeamsTargetDetails, bool?>("installed", row => row.Installed, (row, value) => row.Installed = value);
    }
}
