using Pooshit.Reflection;

namespace Backend.Models.Slack;

/// <summary>The part every Slack Web API answer carries.</summary>
[ReflectType]
public class SlackResponse {
    /// <summary>Whether the call succeeded.</summary>
    public bool Ok { get; set; }

    /// <summary>The Slack error code of a failed call.</summary>
    public string Error { get; set; }
}
