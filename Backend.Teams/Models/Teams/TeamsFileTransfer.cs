using Pooshit.Ocelot.Entities.Attributes;

namespace Backend.Models.Teams;

/// <summary>Private outbound operation, separate from inbound observation authority.</summary>
public sealed class TeamsFileTransfer {
    /// <summary>The caller/resource/UUID identity.</summary>
    [PrimaryKey, Size(64)]
    public string Key { get; set; }

    /// <summary>The original authenticated caller.</summary>
    public long CallerId { get; set; }

    /// <summary>Zero for free sends, otherwise the original origin.</summary>
    public long MessageId { get; set; }

    /// <summary>The canonical logical UUID.</summary>
    public string OperationId { get; set; }

    /// <summary>The durable state-machine position.</summary>
    [Index("stage")]
    public string Stage { get; set; }

    /// <summary>The complete immutable request hash, once initiated.</summary>
    public string BodyHash { get; set; }

    /// <summary>The isolated payload attempt.</summary>
    public string AttemptId { get; set; }

    /// <summary>The stage claim deadline; writes are never reclaimed.</summary>
    public long LeaseUntil { get; set; }

    /// <summary>The original byte deadline.</summary>
    [Index("expiry")]
    public long ExpiresAt { get; set; }

    /// <summary>The hash of the private opaque consent context.</summary>
    [Index("context")]
    public string ContextHash { get; set; }

    /// <summary>The private descriptor, route, consent and provider state.</summary>
    public string Data { get; set; }
}
