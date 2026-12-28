using Pooshit.Reflection;

namespace Backend.Models.Organizations;

/// <summary>An organization as listed by the API.</summary>
[ReflectType]
public class OrganizationDetails {
    /// <summary>The organization identifier.</summary>
    public long? Id { get; set; }

    /// <summary>The organization name.</summary>
    public string Name { get; set; }

    /// <summary>The optional graph anchor identifier.</summary>
    public long? HomeNodeId { get; set; }
}
