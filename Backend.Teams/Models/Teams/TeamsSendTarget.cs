namespace Backend.Models.Teams;

/// <summary>A public Teams free-send payload.</summary>
public sealed class TeamsSendTarget {
    /// <summary>The optional known conversation ID.</summary>
    public string ConversationId { get; set; }

    /// <summary>The optional known Teams account ID.</summary>
    public string UserId { get; set; }
}
