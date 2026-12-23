using Pooshit.Reflection;

namespace Backend.Models.Slack;

/// <summary>A person of the workspace with supplied untrusted names.</summary>
[ReflectType]
public sealed class SlackPersonDetails {
    /// <summary>The Slack user identifier.</summary>
    public string UserId { get; set; }

    /// <summary>The account name.</summary>
    public string Name { get; set; }

    /// <summary>The name the person chose to show.</summary>
    public string DisplayName { get; set; }

    /// <summary>The full name.</summary>
    public string RealName { get; set; }
}
