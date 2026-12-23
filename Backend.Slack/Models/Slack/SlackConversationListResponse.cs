using System.Runtime.Serialization;
using Pooshit.Reflection;

namespace Backend.Models.Slack;

/// <summary>The answer of <c>users.conversations</c>.</summary>
[ReflectType]
public sealed class SlackConversationListResponse : SlackResponse {
    /// <summary>The conversations of this page.</summary>
    public SlackConversation[] Channels { get; set; }

    /// <summary>The paging information.</summary>
    [DataMember(Name = "response_metadata")]
    public SlackResponseMetadata ResponseMetadata { get; set; }
}
