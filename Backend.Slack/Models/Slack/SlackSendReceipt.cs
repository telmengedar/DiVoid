using Backend.Models.Messages;
using Pooshit.Reflection;

namespace Backend.Models.Slack;

/// <summary>The receipt of one free send to Slack.</summary>
[ReflectType]
public sealed class SlackSendReceipt {
    /// <summary>The caller's UUID of this send.</summary>
    public Guid SendId { get; set; }

    /// <summary>The external transport.</summary>
    public string Transport { get; set; }

    /// <summary>The confirmed or uncertain attempt state.</summary>
    public string State { get; set; }

    /// <summary>The conversation the send is bound to.</summary>
    public string ConversationId { get; set; }

    /// <summary>The timestamp Slack confirmed for the posted message.</summary>
    public string OutboundActivityId { get; set; }

    /// <summary>The error code Slack answered to an attempt which was not confirmed.</summary>
    public string SlackCode { get; set; }

    /// <summary>The sent file, absent for a send without one.</summary>
    public MessageFileDescriptor File { get; set; }
}
