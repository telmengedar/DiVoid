using Pooshit.Reflection;

namespace Backend.Models.Slack;

/// <summary>One page of conversations read live from Slack.</summary>
[ReflectType]
public sealed class SlackTargetPage {
    /// <summary>The conversations of this page.</summary>
    public SlackTargetDetails[] Result { get; set; }

    /// <summary>Slack's cursor of the next page, absent on the last page.</summary>
    public string Continue { get; set; }
}
