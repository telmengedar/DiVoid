namespace Backend.Models.Messages;

/// <summary>Supplied native Teams metadata, without private transport references.</summary>
public sealed class TeamsMessageMetadata {
    /// <summary>The supplied conversation type.</summary>
    public string ConversationType { get; set; }

    /// <summary>The opaque native conversation ID.</summary>
    public string ConversationId { get; set; }

    /// <summary>The opaque inbound activity ID.</summary>
    public string ActivityId { get; set; }

    /// <summary>The explicitly supplied channel thread root, when known.</summary>
    public string ThreadRootActivityId { get; set; }

    /// <summary>The supplied Teams team ID.</summary>
    public string TeamId { get; set; }

    /// <summary>The supplied, untrusted team label.</summary>
    public string TeamName { get; set; }

    /// <summary>The supplied Teams channel ID.</summary>
    public string ChannelId { get; set; }

    /// <summary>The supplied, untrusted channel label.</summary>
    public string ChannelName { get; set; }

    /// <summary>The native sender account.</summary>
    public TeamsAccountMetadata From { get; set; }

    /// <summary>Native mention entities in received order, including repeats.</summary>
    public TeamsMentionMetadata[] Mentions { get; set; }

    /// <summary>Supplied attachment labels and media types only.</summary>
    public TeamsAttachmentMetadata[] Attachments { get; set; }

    /// <summary>The untrusted object submitted by a textless native message.</summary>
    public TeamsSubmitMetadata Submit { get; set; }
}
