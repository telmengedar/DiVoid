using Pooshit.Reflection;

namespace Backend.Models.Slack;

/// <summary>The public Slack channel metadata of one inbox message.</summary>
[ReflectType]
public sealed class SlackInboxMessageDetails {
    /// <summary>The delivered inbox message identifier.</summary>
    public long MessageId { get; set; }

    /// <summary>The looked up sender label, not verified identity or authority.</summary>
    public string ExternalAuthorDisplayName { get; set; }

    /// <summary>The Slack origin.</summary>
    public SlackMessageMetadata Slack { get; set; }
}
