namespace Backend.Models.Messages;

/// <summary>Public attachment metadata, excluding content and URLs.</summary>
public sealed class TeamsAttachmentMetadata {
    /// <summary>The supplied media type.</summary>
    public string ContentType { get; set; }

    /// <summary>The supplied, untrusted attachment label.</summary>
    public string Name { get; set; }
}
