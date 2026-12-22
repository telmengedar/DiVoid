namespace Backend.Models.Slack;

/// <summary>The answer of <c>users.info</c>.</summary>
public sealed class SlackUserResponse : SlackResponse {
    /// <summary>The looked up user.</summary>
    public SlackUser User { get; set; }
}
