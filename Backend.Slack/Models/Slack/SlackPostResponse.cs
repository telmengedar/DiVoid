using Pooshit.Reflection;

namespace Backend.Models.Slack;

/// <summary>The answer of <c>chat.postMessage</c>.</summary>
[ReflectType]
public sealed class SlackPostResponse : SlackResponse {
    /// <summary>The timestamp of the posted message.</summary>
    public string Ts { get; set; }
}
