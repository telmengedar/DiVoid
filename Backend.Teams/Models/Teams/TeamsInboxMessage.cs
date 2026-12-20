using Pooshit.Ocelot.Entities.Attributes;

namespace Backend.Models.Teams;

/// <summary>The Teams channel metadata of one inbox message the Teams transport delivered.</summary>
public sealed class TeamsInboxMessage {
    /// <summary>The delivered inbox message identifier.</summary>
    [PrimaryKey, DefaultValue(0)]
    public long MessageId { get; set; }

    /// <summary>The inbox message recipient.</summary>
    [Index("recipient"), DefaultValue(0)]
    public long RecipientId { get; set; }

    /// <summary>The optional server-observed external display label, not verified identity.</summary>
    [Size(256)]
    public string ExternalAuthorDisplayName { get; set; }

    /// <summary>The immutable public Teams snapshot, serialized as JSON.</summary>
    public string Metadata { get; set; }
}
