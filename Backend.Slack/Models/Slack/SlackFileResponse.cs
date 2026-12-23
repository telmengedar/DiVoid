using Pooshit.Reflection;

namespace Backend.Models.Slack;

/// <summary>The answer of <c>files.info</c>.</summary>
[ReflectType]
public sealed class SlackFileResponse : SlackResponse {
    /// <summary>The described file.</summary>
    public SlackHostedFile File { get; set; }
}
