using System.Runtime.Serialization;
using Pooshit.Reflection;

namespace Backend.Models.Slack;

/// <summary>The outer body of a Slack event callback.</summary>
[ReflectType]
public sealed class SlackEnvelope {
    /// <summary>The Slack app identifier.</summary>
    [DataMember(Name = "api_app_id")]
    public string ApiAppId { get; set; }

    /// <summary>The workspace of the installation.</summary>
    [DataMember(Name = "team_id")]
    public string TeamId { get; set; }

    /// <summary>Whether the conversation is shared with another organization.</summary>
    [DataMember(Name = "is_ext_shared_channel")]
    public bool? IsExtSharedChannel { get; set; }

    /// <summary>The subscribed event.</summary>
    public SlackEvent Event { get; set; }
}
