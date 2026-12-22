using Backend.Services.Teams;
using Pooshit.Ocelot.Fields;

namespace Backend.Models.Teams;

/// <summary>Whitelists public Teams observation fields.</summary>
public sealed class TeamsPersonMapper : FieldMapper<TeamsPersonDetails, TeamsPerson> {
    /// <summary>Creates the public projection.</summary>
    public TeamsPersonMapper() : base(Mappings()) { }

    static IEnumerable<FieldMapping<TeamsPersonDetails>> Mappings() {
        yield return new FieldMapping<TeamsPersonDetails, string>("userid", row => row.UserId, (row, value) => row.UserId = value);
        yield return new FieldMapping<TeamsPersonDetails, string>("aadobjectid", row => row.AadObjectId, (row, value) => row.AadObjectId = value);
        yield return new FieldMapping<TeamsPersonDetails, string>("displayname", row => row.DisplayName, (row, value) => row.DisplayName = TeamsPublicText.Label(value));
        yield return new FieldMapping<TeamsPersonDetails, DateTime>("lastseen", row => row.LastSeen, (row, value) => row.LastSeen = value);
    }
}
