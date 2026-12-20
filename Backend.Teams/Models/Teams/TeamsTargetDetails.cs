namespace Backend.Models.Teams;

/// <summary>Public supplied Teams observation metadata.</summary>
public sealed class TeamsTargetDetails {
    /// <summary>The opaque observed conversation ID.</summary>
    public string ConversationId { get; set; }

    /// <summary>The supplied conversation type.</summary>
    public string Type { get; set; }

    /// <summary>The supplied team ID.</summary>
    public string TeamId { get; set; }

    /// <summary>The last supplied team label.</summary>
    public string TeamName { get; set; }

    /// <summary>The supplied channel ID.</summary>
    public string ChannelId { get; set; }

    /// <summary>The last supplied channel label.</summary>
    public string ChannelName { get; set; }

    /// <summary>The latest observed bot membership, or unknown.</summary>
    public bool? Installed { get; set; }
}
