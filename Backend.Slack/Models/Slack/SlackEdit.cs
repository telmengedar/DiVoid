using Pooshit.Reflection;

namespace Backend.Models.Slack;

/// <summary>The mark of an edited Slack message.</summary>
[ReflectType]
public sealed class SlackEdit {
    /// <summary>The time of the edit.</summary>
    public string Ts { get; set; }
}
