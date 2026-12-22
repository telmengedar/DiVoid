using System.Runtime.Serialization;
using Pooshit.Reflection;

namespace Backend.Models.Slack;

/// <summary>The answer of <c>auth.test</c>.</summary>
[ReflectType]
public sealed class SlackIdentityResponse : SlackResponse {
    /// <summary>The workspace of the bot token.</summary>
    [DataMember(Name = "team_id")]
    public string TeamId { get; set; }

    /// <summary>The bot's own user.</summary>
    [DataMember(Name = "user_id")]
    public string UserId { get; set; }
}
