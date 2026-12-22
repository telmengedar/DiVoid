using System.Runtime.Serialization;
using Pooshit.Reflection;

namespace Backend.Models.Slack;

/// <summary>The names of a Slack profile.</summary>
[ReflectType]
public sealed class SlackUserProfile {
    /// <summary>The name the user chose to show.</summary>
    [DataMember(Name = "display_name")]
    public string DisplayName { get; set; }

    /// <summary>The full name.</summary>
    [DataMember(Name = "real_name")]
    public string RealName { get; set; }
}
