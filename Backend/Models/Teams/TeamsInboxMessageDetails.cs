using Backend.Models.Messages;

namespace Backend.Models.Teams;

/// <summary>The public Teams channel metadata of one inbox message.</summary>
public sealed class TeamsInboxMessageDetails {
    /// <summary>The delivered inbox message identifier.</summary>
    public long MessageId { get; set; }

    /// <summary>The optional server-observed external display label, not verified identity or authority.</summary>
    public string ExternalAuthorDisplayName { get; set; }

    /// <summary>The server-observed native Teams snapshot.</summary>
    public TeamsMessageMetadata Teams { get; set; }
}
