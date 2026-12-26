using Backend.Formatters;
using Pooshit.Reflection;

namespace Backend.Models.Slack;

/// <summary>The destination of a free send, exactly one of both.</summary>
[AcceptedReadFields(typeof(SlackTargetDetails), typeof(SlackPersonDetails), typeof(SlackMessageMetadata))]
[ReflectType]
public sealed class SlackSendTarget {
    /// <summary>A channel, group or direct message conversation.</summary>
    public string ConversationId { get; set; }

    /// <summary>A person who is written to directly.</summary>
    public string UserId { get; set; }
}
