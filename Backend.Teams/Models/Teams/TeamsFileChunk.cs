using Pooshit.Ocelot.Entities.Attributes;

namespace Backend.Models.Teams;

/// <summary>One outbound chunk, never an inbound-file reference.</summary>
public sealed class TeamsFileChunk {
    /// <summary>The operation/attempt/ordinal digest.</summary>
    [PrimaryKey, Size(64)]
    public string Key { get; set; }

    /// <summary>The outbound owner.</summary>
    [Index("owner")]
    public string OwnerKey { get; set; }

    /// <summary>The isolated staging attempt.</summary>
    public string AttemptId { get; set; }

    /// <summary>The zero-based ordinal.</summary>
    public int Ordinal { get; set; }

    /// <summary>At most one MiB of exact file bytes.</summary>
    public byte[] Bytes { get; set; }
}
