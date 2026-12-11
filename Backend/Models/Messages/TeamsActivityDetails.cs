namespace Backend.Models.Messages;

/// <summary>The untrusted recipient content view of a privately retained activity.</summary>
public sealed class TeamsActivityDetails {
    /// <summary>The original inbox observation identifier.</summary>
    public long MessageId { get; set; }

    /// <summary>Captured or not-captured for prefeature origins.</summary>
    public string Availability { get; set; }

    /// <summary>The transport name.</summary>
    public string Transport { get; set; } = "teams";

    /// <summary>The supplied native activity name.</summary>
    public string ActivityName { get; set; }

    /// <summary>The supplied native activity identifier.</summary>
    public string NativeActivityId { get; set; }

    /// <summary>The supplied conversation identifier.</summary>
    public string ConversationId { get; set; }

    /// <summary>The supplied reply correlation, never a destination.</summary>
    public string ReplyToId { get; set; }

    /// <summary>The supplied provider timestamp.</summary>
    public string Timestamp { get; set; }

    /// <summary>The retained raw availability, without exposing those private bytes.</summary>
    public bool RawRetained { get; set; }

    /// <summary>The native interpretation result.</summary>
    public string Interpretation { get; set; }

    /// <summary>The original-message, message-redelivery-variant or event classification.</summary>
    public string ObservationKind { get; set; }

    /// <summary>The first server receipt time in Unix seconds.</summary>
    public long ObservedAt { get; set; }

    /// <summary>The logical expiration after consumption.</summary>
    public long? ExpiresAt { get; set; }

    /// <summary>The separate human-readable convenience projection.</summary>
    public string ReadableText { get; set; }

    /// <summary>The recorded protocol handling.</summary>
    public TeamsActivityProtocol Protocol { get; set; }

    /// <summary>The supplied native activity type.</summary>
    public string ActivityType { get; set; }

    /// <summary>The original message correlated to a redelivery variant.</summary>
    public long? OriginalMessageId { get; set; }

    /// <summary>The exact-byte delivery count.</summary>
    public long ReceiptCount { get; set; }

    /// <summary>The last receipt time in Unix seconds.</summary>
    public long LastReceivedAt { get; set; }

    /// <summary>Whether original-origin replies are supported.</summary>
    public bool Replyable { get; set; }

    /// <summary>The supplied content with private capabilities substituted.</summary>
    public Dictionary<string, object> Activity { get; set; }

    /// <summary>The paths whose private values were withheld.</summary>
    public TeamsContentOmission[] Omissions { get; set; }

    /// <summary>The original zero-based attachment index.</summary>
    public TeamsAttachmentMetadata[] Attachments { get; set; }
}
