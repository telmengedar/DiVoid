using Backend.Models.Teams;

namespace Backend.Models.Messages;

/// <summary>An explicitly requested external reply with optional formatting.</summary>
public class MessageReplyBody {
    /// <summary>The response text.</summary>
    public string Body { get; set; }

    /// <summary>The optional markdown or adaptiveCard format.</summary>
    public string Format { get; set; }

    /// <summary>The exact previously staged file descriptor for format=file.</summary>
    public TeamsFileDescriptor File { get; set; }

    /// <summary>The optional supplied Adaptive Card object.</summary>
    public Dictionary<string, object> Card { get; set; }

    /// <summary>The optional supplied native mention identities.</summary>
    public TeamsSendMention[] Mentions { get; set; }
}
