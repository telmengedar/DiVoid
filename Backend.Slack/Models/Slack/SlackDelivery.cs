using Backend.Models.Messages;
using Pooshit.Ocelot.Entities.Attributes;

namespace Backend.Models.Slack;

/// <summary>One logical send to Slack with its frozen destination and outcome.</summary>
public sealed class SlackDelivery {
    /// <summary>The inbox message which is answered.</summary>
    [Unique("delivery"), Index("origin"), DefaultValue(0)]
    public long MessageId { get; set; }

    /// <summary>The user who sends.</summary>
    [Unique("delivery"), DefaultValue(0)]
    public long CallerId { get; set; }

    /// <summary>The caller's canonical nonzero UUID of this send.</summary>
    [Unique("delivery"), Size(36)]
    public string SendId { get; set; }

    /// <summary>The conversation frozen with the claim.</summary>
    public string ConversationId { get; set; }

    /// <summary>The thread frozen with the claim, absent for a message outside threads.</summary>
    public string ThreadTs { get; set; }

    /// <summary>The digest of the payload of this UUID.</summary>
    [Size(64)]
    public string BodyHash { get; set; }

    /// <summary>The claim and external outcome.</summary>
    [DefaultValue(0)]
    public DeliveryState State { get; set; }

    /// <summary>The start of the latest attempt in UTC Unix seconds.</summary>
    public long? AttemptStartedAt { get; set; }

    /// <summary>The timestamp Slack confirmed for the posted message.</summary>
    public string SlackTs { get; set; }

    /// <summary>The error code Slack answered.</summary>
    public string ErrorCode { get; set; }
}
