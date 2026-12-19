using Backend.Models.Messages;
using Pooshit.Json;
using Pooshit.Ocelot.Fields;
using Pooshit.Ocelot.Tokens;

namespace Backend.Models.Teams;

/// <summary>Whitelists public Teams inbox message fields.</summary>
public sealed class TeamsInboxMessageMapper : FieldMapper<TeamsInboxMessageDetails, TeamsInboxMessage> {
    /// <summary>Creates the public projection.</summary>
    public TeamsInboxMessageMapper() : base(Mappings()) { }

    static IEnumerable<FieldMapping<TeamsInboxMessageDetails>> Mappings() {
        yield return new FieldMapping<TeamsInboxMessageDetails, long>("messageid", row => row.MessageId, (row, value) => row.MessageId = value);
        yield return new FieldMapping<TeamsInboxMessageDetails, string>("externalauthordisplayname", row => row.ExternalAuthorDisplayName, (row, value) => row.ExternalAuthorDisplayName = value);
        yield return new FieldMapping<TeamsInboxMessageDetails, string>("teams", DB.Property<TeamsInboxMessage>(row => row.Metadata, "teamsinboxmessage"), (row, value) => row.Teams = value == null ? null : Json.Read<TeamsMessageMetadata>(value));
    }
}
