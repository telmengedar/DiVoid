using Pooshit.Reflection;

namespace Backend.Models.Slack;

/// <summary>A conversation the bot is in and can be written to.</summary>
[ReflectType]
public sealed class SlackTargetDetails {
    /// <summary>The conversation identifier.</summary>
    public string ConversationId { get; set; }

    /// <summary>One of <c>public_channel</c>, <c>private_channel</c>, <c>mpim</c> or <c>im</c>.</summary>
    public string Type { get; set; }

    /// <summary>The supplied untrusted channel or group name, absent for a direct message.</summary>
    public string Name { get; set; }

    /// <summary>The person of a direct message.</summary>
    public string UserId { get; set; }
}
