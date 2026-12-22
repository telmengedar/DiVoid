using Pooshit.Ocelot.Entities.Attributes;

namespace Backend.Models.Slack;

/// <summary>One delivered Slack message with its origin.</summary>
public sealed class SlackInbound {
    /// <summary>The delivered inbox message identifier.</summary>
    [PrimaryKey, DefaultValue(0)]
    public long MessageId { get; set; }

    /// <summary>The original recipient.</summary>
    [Index("recipient"), DefaultValue(0)]
    public long RecipientId { get; set; }

    /// <summary>What was delivered.</summary>
    [Size(16)]
    public string Kind { get; set; }

    /// <summary>Whether a reply can be sent to it.</summary>
    [DefaultValue(0)]
    public bool Replyable { get; set; }

    /// <summary>The digest which identifies one user action across redeliveries.</summary>
    [Unique("event"), Size(64)]
    public string EventKey { get; set; }

    /// <summary>The conversation identifier.</summary>
    public string ConversationId { get; set; }

    /// <summary>The thread the message belongs to, absent outside threads.</summary>
    public string ThreadTs { get; set; }

    /// <summary>The Slack sender.</summary>
    public string SenderId { get; set; }

    /// <summary>The looked up sender label, not verified identity or authority.</summary>
    [Size(256)]
    public string SenderName { get; set; }

    /// <summary>The workspace of the sender.</summary>
    public string SenderWorkspaceId { get; set; }

    /// <summary>The received request without its capabilities, serialized as JSON.</summary>
    public string Payload { get; set; }

    /// <summary>The expiration in UTC Unix seconds, set after the inbox message is gone.</summary>
    [Index("expiry")]
    public long? ExpiresAt { get; set; }
}
