using System.Runtime.Serialization;
using Pooshit.Reflection;

namespace Backend.Models.Slack;

/// <summary>The place of a used Slack element.</summary>
[ReflectType]
public sealed class SlackInteractionContainer {
    /// <summary>The timestamp of the message which holds the element.</summary>
    [DataMember(Name = "message_ts")]
    public string MessageTs { get; set; }
}
