namespace Backend.Models.Slack;

/// <summary>The answer of <c>conversations.info</c>.</summary>
public sealed class SlackConversationResponse : SlackResponse {
    /// <summary>The looked up conversation.</summary>
    public SlackConversation Channel { get; set; }
}
