using Pooshit.Ocelot.Entities.Attributes;

namespace Backend.Models.Messages;

/// <summary>A private immutable delivered activity and its recipient-owned observation.</summary>
public sealed class TeamsActivityObservation {
    /// <summary>The owning inbox observation identifier.</summary>
    [PrimaryKey, DefaultValue(0)]
    public long MessageId { get; set; }

    /// <summary>The scoped first-message or exact event fingerprint.</summary>
    [Unique("activity"), Size(64)]
    public string Key { get; set; }

    /// <summary>The configured authenticated bot application.</summary>
    public string BotAppId { get; set; }

    /// <summary>The authenticated tenant.</summary>
    public string TenantId { get; set; }

    /// <summary>The original bound recipient.</summary>
    public long RecipientId { get; set; }

    /// <summary>The supplied native activity type.</summary>
    public string Type { get; set; }

    /// <summary>The supplied conversation identifier, when present.</summary>
    public string ConversationId { get; set; }

    /// <summary>The supplied native activity identifier, when present.</summary>
    public string NativeActivityId { get; set; }

    /// <summary>The first server receipt time in Unix seconds.</summary>
    public long ObservedAt { get; set; }

    /// <summary>The protocol handling outcome without execution authority.</summary>
    public string ProtocolOutcome { get; set; }

    /// <summary>The original-message, message-redelivery-variant or event classification.</summary>
    public string ObservationKind { get; set; }

    /// <summary>The typed or uninterpreted native interpretation.</summary>
    public string Interpretation { get; set; }

    /// <summary>The optional first message correlated to a redelivery variant.</summary>
    public long? OriginalMessageId { get; set; }

    /// <summary>The number of exact-byte deliveries observed.</summary>
    public long ReceiptCount { get; set; }

    /// <summary>The last receipt time in Unix seconds.</summary>
    public long LastReceivedAt { get; set; }

    /// <summary>The exact validated HTTP body bytes.</summary>
    public byte[] RawActivity { get; set; }

    /// <summary>Whether the observation has an original reply origin.</summary>
    public bool Replyable { get; set; }

    /// <summary>The recorded native HTTP outcome.</summary>
    public int ProtocolStatus { get; set; }

    /// <summary>Whether private attachment records were seeded atomically.</summary>
    [DefaultValue(false)]
    public bool AttachmentCapturesSeeded { get; set; }

    /// <summary>The consumption time in Unix seconds.</summary>
    public long? ConsumedAt { get; set; }

    /// <summary>The logical expiration in Unix seconds.</summary>
    [Index("expiry")]
    public long? ExpiresAt { get; set; }
}
