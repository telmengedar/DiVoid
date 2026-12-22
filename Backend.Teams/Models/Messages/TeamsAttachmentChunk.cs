using Pooshit.Ocelot.Entities.Attributes;

namespace Backend.Models.Messages;

/// <summary>Private at-most-one-MiB chunk isolated to a capture attempt.</summary>
public sealed class TeamsAttachmentChunk {
    /// <summary>The capture/attempt/ordinal identity.</summary>
    [PrimaryKey, Size(160)]
    public string Key { get; set; }

    /// <summary>The parent observation.</summary>
    [Index("observation")]
    public long MessageId { get; set; }

    /// <summary>The original attachment index.</summary>
    public int NativeIndex { get; set; }

    /// <summary>The owning capture attempt.</summary>
    public string AttemptId { get; set; }

    /// <summary>The zero-based ordinal.</summary>
    public int Ordinal { get; set; }

    /// <summary>The exact bounded bytes.</summary>
    public byte[] Bytes { get; set; }
}
