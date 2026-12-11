namespace Backend.Models.Messages;

/// <summary>Public attachment metadata, excluding content and URLs.</summary>
public sealed class TeamsAttachmentMetadata {
    /// <summary>The original zero-based native attachment position.</summary>
    public int Index { get; set; }

    /// <summary>The byte availability, independent from supplied metadata.</summary>
    public string Availability { get; set; }

    /// <summary>The supplied media type.</summary>
    public string ContentType { get; set; }

    /// <summary>The supplied, untrusted attachment label.</summary>
    public string Name { get; set; }
}
