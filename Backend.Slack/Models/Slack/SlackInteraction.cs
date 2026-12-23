using System.Runtime.Serialization;
using Pooshit.Reflection;

namespace Backend.Models.Slack;

/// <summary>The fields of a Slack interaction which DiVoid reads.</summary>
[ReflectType]
public sealed class SlackInteraction {
    /// <summary>The Slack app identifier.</summary>
    [DataMember(Name = "api_app_id")]
    public string ApiAppId { get; set; }

    /// <summary>The single-use identifier of the click.</summary>
    [DataMember(Name = "trigger_id")]
    public string TriggerId { get; set; }

    /// <summary>The workspace of the installation.</summary>
    public SlackReference Team { get; set; }

    /// <summary>The user who clicked.</summary>
    public SlackUser User { get; set; }

    /// <summary>The conversation of the clicked message.</summary>
    public SlackReference Channel { get; set; }

    /// <summary>Where the clicked element sits.</summary>
    public SlackInteractionContainer Container { get; set; }

    /// <summary>The clicked message.</summary>
    public SlackClickedMessage Message { get; set; }

    /// <summary>The used elements.</summary>
    public SlackAction[] Actions { get; set; }

    /// <summary>The values of the form fields.</summary>
    public Dictionary<string, object> State { get; set; }
}
