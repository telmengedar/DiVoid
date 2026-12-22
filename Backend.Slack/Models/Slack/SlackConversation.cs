using System.Runtime.Serialization;
using Pooshit.Reflection;

namespace Backend.Models.Slack;

/// <summary>The fields of a Slack conversation which DiVoid reads.</summary>
[ReflectType]
public sealed class SlackConversation {
    /// <summary>Whether the bot is a member.</summary>
    [DataMember(Name = "is_member")]
    public bool? IsMember { get; set; }

    /// <summary>Whether it is a direct message.</summary>
    [DataMember(Name = "is_im")]
    public bool? IsIm { get; set; }

    /// <summary>Whether it is a group direct message.</summary>
    [DataMember(Name = "is_mpim")]
    public bool? IsMpim { get; set; }
}
