using Pooshit.Reflection;

namespace Backend.Models.Slack;

/// <summary>One message which shows a file.</summary>
[ReflectType]
public sealed class SlackShare {
    /// <summary>The message timestamp.</summary>
    public string Ts { get; set; }
}
