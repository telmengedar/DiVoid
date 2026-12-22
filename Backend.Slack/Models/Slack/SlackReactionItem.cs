using Pooshit.Reflection;

namespace Backend.Models.Slack;

/// <summary>The thing a Slack reaction is attached to.</summary>
[ReflectType]
public sealed class SlackReactionItem {
    /// <summary>The kind of the thing.</summary>
    public string Type { get; set; }

    /// <summary>The conversation of a reacted message.</summary>
    public string Channel { get; set; }

    /// <summary>The timestamp of a reacted message.</summary>
    public string Ts { get; set; }
}
