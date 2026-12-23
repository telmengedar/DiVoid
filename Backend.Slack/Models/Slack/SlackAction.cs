using System.Runtime.Serialization;
using Pooshit.Reflection;

namespace Backend.Models.Slack;

/// <summary>One used element of a Slack message.</summary>
[ReflectType]
public sealed class SlackAction {
    /// <summary>The element type.</summary>
    public string Type { get; set; }

    /// <summary>The block which holds the element.</summary>
    [DataMember(Name = "block_id")]
    public string BlockId { get; set; }

    /// <summary>The identifier of the element in its block.</summary>
    [DataMember(Name = "action_id")]
    public string ActionId { get; set; }

    /// <summary>The value of a button.</summary>
    public string Value { get; set; }

    /// <summary>The time of the use.</summary>
    [DataMember(Name = "action_ts")]
    public string ActionTs { get; set; }
}
