using Pooshit.Reflection;

namespace Backend.Models.Slack;

/// <summary>One page of people read live from Slack.</summary>
[ReflectType]
public sealed class SlackPersonPage {
    /// <summary>The people of this page.</summary>
    public SlackPersonDetails[] Result { get; set; }

    /// <summary>Slack's cursor of the next page, absent on the last page.</summary>
    public string Continue { get; set; }
}
