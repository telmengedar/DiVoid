using Backend.Models.Messages;

namespace Backend.Models.Teams;

/// <summary>A public Teams free-send payload.</summary>
public sealed class TeamsSendRequest {
    /// <summary>The caller-persisted UUIDv4.</summary>
    public string SendId { get; set; }

    /// <summary>The exclusive conversation or account target.</summary>
    public TeamsSendTarget Target { get; set; }

    /// <summary>The optional explicit channel thread root.</summary>
    public string ThreadRootActivityId { get; set; }

    /// <summary>The markdown or adaptiveCard payload format.</summary>
    public string Format { get; set; }

    /// <summary>The exact previously staged file descriptor for format=file.</summary>
    public MessageFileDescriptor File { get; set; }

    /// <summary>The exact markdown body.</summary>
    public string Text { get; set; }

    /// <summary>The supplied Adaptive Card object.</summary>
    public Dictionary<string, object> Card { get; set; }

    /// <summary>The supplied native mention identities.</summary>
    public MessageMention[] Mentions { get; set; }
}
