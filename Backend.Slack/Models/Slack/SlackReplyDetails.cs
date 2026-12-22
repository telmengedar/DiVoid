using Backend.Models.Messages;
using Pooshit.Reflection;

namespace Backend.Models.Slack;

/// <summary>The receipt of one reply sent to Slack.</summary>
[ReflectType]
public sealed class SlackReplyDetails : MessageReplyDetails {
    /// <summary>The error code Slack answered to an attempt which was not confirmed.</summary>
    public string SlackCode { get; set; }
}
