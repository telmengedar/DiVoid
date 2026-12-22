namespace Backend.Models.Messages;

/// <summary>The public receipt for an explicit external reply.</summary>
public class MessageReplyReceipt {
    /// <summary>The original inbox message identifier.</summary>
    public long MessageId { get; set; }

    /// <summary>The external reply transport.</summary>
    public string Transport { get; set; }

    /// <summary>The confirmed or uncertain attempt state.</summary>
    public string State { get; set; }

    /// <summary>The additive file workflow receipt of the delivering channel.</summary>
    public MessageFileDescriptor File { get; set; }

    /// <summary>The outbound activity identifier confirmed by the channel.</summary>
    public string OutboundActivityId { get; set; }
}
