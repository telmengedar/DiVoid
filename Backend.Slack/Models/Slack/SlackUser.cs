using System.Runtime.Serialization;
using Pooshit.Reflection;

namespace Backend.Models.Slack;

/// <summary>The fields of a Slack user which DiVoid reads.</summary>
[ReflectType]
public sealed class SlackUser {
    /// <summary>The user identifier.</summary>
    public string Id { get; set; }

    /// <summary>Whether the account was deactivated.</summary>
    public bool? Deleted { get; set; }

    /// <summary>The workspace of the user.</summary>
    [DataMember(Name = "team_id")]
    public string TeamId { get; set; }

    /// <summary>The account name.</summary>
    public string Name { get; set; }

    /// <summary>The full name.</summary>
    [DataMember(Name = "real_name")]
    public string RealName { get; set; }

    /// <summary>The profile names.</summary>
    public SlackUserProfile Profile { get; set; }

    /// <summary>Whether the user is a bot.</summary>
    [DataMember(Name = "is_bot")]
    public bool? IsBot { get; set; }

    /// <summary>Whether the user is a workflow bot.</summary>
    [DataMember(Name = "is_workflow_bot")]
    public bool? IsWorkflowBot { get; set; }

    /// <summary>Whether the user is an agent bot.</summary>
    [DataMember(Name = "is_agentforce_bot")]
    public bool? IsAgentforceBot { get; set; }

    /// <summary>Whether the user belongs to a workspace unknown to this one.</summary>
    [DataMember(Name = "is_stranger")]
    public bool? IsStranger { get; set; }

    /// <summary>Whether the user is external to the organization.</summary>
    [DataMember(Name = "is_external")]
    public bool? IsExternal { get; set; }

    /// <summary>Whether the user is a guest.</summary>
    [DataMember(Name = "is_restricted")]
    public bool? IsRestricted { get; set; }

    /// <summary>Whether the user is a single-channel guest.</summary>
    [DataMember(Name = "is_ultra_restricted")]
    public bool? IsUltraRestricted { get; set; }
}
