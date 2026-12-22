using Pooshit.Reflection;

namespace Backend.Models.Slack;

/// <summary>The retained content of one delivered Slack message.</summary>
[ReflectType]
public sealed class SlackActivityDetails {
    /// <summary>The delivered inbox message identifier.</summary>
    public long MessageId { get; set; }

    /// <summary>Always set: every content field comes from outside DiVoid.</summary>
    public bool Untrusted { get; set; }

    /// <summary>The looked up sender label, not verified identity or authority.</summary>
    public string ExternalAuthorDisplayName { get; set; }

    /// <summary>The Slack origin.</summary>
    public SlackMessageMetadata Slack { get; set; }

    /// <summary>The expiration in UTC Unix seconds, absent while the inbox message exists.</summary>
    public long? ExpiresAt { get; set; }

    /// <summary>The attached file descriptions.</summary>
    public SlackFile[] Attachments { get; set; }

    /// <summary>The received request without its capabilities.</summary>
    public Dictionary<string, object> Payload { get; set; }
}
