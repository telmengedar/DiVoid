using Pooshit.Reflection;

namespace Backend.Models.Slack;

/// <summary>The answer of <c>files.list</c>.</summary>
[ReflectType]
public sealed class SlackFileListResponse : SlackResponse {
    /// <summary>The listed files.</summary>
    public SlackHostedFile[] Files { get; set; }
}
