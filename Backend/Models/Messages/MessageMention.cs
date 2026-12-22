namespace Backend.Models.Messages;

/// <summary>A supplied identity to mention in an outbound message.</summary>
public sealed class MessageMention {
    /// <summary>The exact channel account ID.</summary>
    public string Id { get; set; }

    /// <summary>The literal display label used in mention tags.</summary>
    public string Name { get; set; }
}
