namespace Backend.Models.Messages;

/// <summary>A native mention plus its supplied literal text.</summary>
public sealed class TeamsMentionMetadata : TeamsAccountMetadata {
    /// <summary>The untrusted literal mention text.</summary>
    public string Text { get; set; }
}
