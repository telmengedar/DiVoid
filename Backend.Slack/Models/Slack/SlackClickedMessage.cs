using System.Runtime.Serialization;
using Pooshit.Reflection;

namespace Backend.Models.Slack;

/// <summary>The message on which a Slack element was used.</summary>
[ReflectType]
public sealed class SlackClickedMessage {
    /// <summary>The thread the message belongs to.</summary>
    [DataMember(Name = "thread_ts")]
    public string ThreadTs { get; set; }

    /// <summary>The blocks of the message.</summary>
    public object[] Blocks { get; set; }
}
