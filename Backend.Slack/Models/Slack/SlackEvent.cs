using System.Runtime.Serialization;
using Pooshit.Reflection;

namespace Backend.Models.Slack;

/// <summary>The fields of a Slack event which DiVoid reads.</summary>
[ReflectType]
public sealed class SlackEvent {
    /// <summary>The message subtype.</summary>
    public string Subtype { get; set; }

    /// <summary>The conversation identifier.</summary>
    public string Channel { get; set; }

    /// <summary>The kind of the conversation, absent on a mention.</summary>
    [DataMember(Name = "channel_type")]
    public string ChannelType { get; set; }

    /// <summary>The acting user.</summary>
    public string User { get; set; }

    /// <summary>The message text.</summary>
    public string Text { get; set; }

    /// <summary>The message timestamp, which identifies it in its conversation.</summary>
    public string Ts { get; set; }

    /// <summary>The thread the message belongs to.</summary>
    [DataMember(Name = "thread_ts")]
    public string ThreadTs { get; set; }

    /// <summary>The identifier of a bot author.</summary>
    [DataMember(Name = "bot_id")]
    public string BotId { get; set; }

    /// <summary>The description of a bot author.</summary>
    [DataMember(Name = "bot_profile")]
    public Dictionary<string, object> BotProfile { get; set; }

    /// <summary>The attached files.</summary>
    public SlackFile[] Files { get; set; }
}
