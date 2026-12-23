using Backend.Models.Messages;
using Pooshit.Reflection;

namespace Backend.Models.Slack;

/// <summary>One explicit message which answers nothing.</summary>
[ReflectType]
public sealed class SlackSendRequest : MessageReplyBody {
    /// <summary>The nonzero caller-generated UUID saved before the first attempt.</summary>
    public string SendId { get; set; }

    /// <summary>Where the message goes.</summary>
    public SlackSendTarget Target { get; set; }
}
