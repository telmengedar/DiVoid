namespace Backend.Models.Messages;

/// <summary>An explicitly requested external reply with optional formatting.</summary>
public class MessageReplyBody {
    /// <summary>The response text.</summary>
    public string Body { get; set; }

    /// <summary>The optional payload format of the delivering channel.</summary>
    public string Format { get; set; }

    /// <summary>The exact previously staged file descriptor for format=file.</summary>
    public MessageFileDescriptor File { get; set; }

    /// <summary>The optional supplied card object, opaque to the core.</summary>
    public Dictionary<string, object> Card { get; set; }

    /// <summary>The optional supplied native mention identities.</summary>
    public MessageMention[] Mentions { get; set; }
}
