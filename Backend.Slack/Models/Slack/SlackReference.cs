using Pooshit.Reflection;

namespace Backend.Models.Slack;

/// <summary>A Slack object named by its identifier.</summary>
[ReflectType]
public sealed class SlackReference {
    /// <summary>The identifier.</summary>
    public string Id { get; set; }
}
