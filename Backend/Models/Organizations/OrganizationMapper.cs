using Pooshit.Ocelot.Fields;

namespace Backend.Models.Organizations;

/// <summary>Maps organization fields.</summary>
public class OrganizationMapper() : FieldMapper<OrganizationDetails, Organization>(Mappings()) {
    static IEnumerable<FieldMapping<OrganizationDetails>> Mappings() {
        yield return new FieldMapping<OrganizationDetails, long>("id", o => o.Id, (o, v) => o.Id = v);
        yield return new FieldMapping<OrganizationDetails, string>("name", o => o.Name, (o, v) => o.Name = v);
        yield return new FieldMapping<OrganizationDetails, long?>("homeNodeId", o => o.HomeNodeId, (o, v) => o.HomeNodeId = v);
    }
}
