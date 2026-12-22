using System.Runtime.Serialization;
using Pooshit.Reflection;

namespace Backend.Models.Slack;

/// <summary>The answer of <c>users.list</c>.</summary>
[ReflectType]
public sealed class SlackUserListResponse : SlackResponse {
    /// <summary>The users of this page.</summary>
    public SlackUser[] Members { get; set; }

    /// <summary>The paging information.</summary>
    [DataMember(Name = "response_metadata")]
    public SlackResponseMetadata ResponseMetadata { get; set; }
}
