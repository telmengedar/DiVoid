using Pooshit.Reflection;

namespace Backend.Models.Slack;

/// <summary>The public Slack origin of one inbox message.</summary>
[ReflectType]
public sealed class SlackMessageMetadata {
    /// <summary>What was delivered.</summary>
    public string Kind { get; set; }

    /// <summary>Whether a reply can be sent to it.</summary>
    public bool Replyable { get; set; }

    /// <summary>The conversation identifier.</summary>
    public string ConversationId { get; set; }

    /// <summary>The thread the message belongs to, absent outside threads.</summary>
    public string ThreadTs { get; set; }

    /// <summary>The Slack sender.</summary>
    public string SenderId { get; set; }

    /// <summary>The workspace of the sender.</summary>
    public string SenderWorkspaceId { get; set; }
}
