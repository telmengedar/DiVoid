using Backend.Models.Nodes;
using Backend.Services.NodeChanges;

namespace Backend.Services.ChangeStreams;

/// <summary>One committed change as every process may learn it: a node, a recipient's inbox, or a key's or user's authority.</summary>
internal sealed record ChangeRecord {
    /// <summary>The node facts before the change, or null when no node existed.</summary>
    public NodeChangeFact Before { get; init; }

    /// <summary>The node facts after the change, or null when no node remains.</summary>
    public NodeChangeFact After { get; init; }

    /// <summary>The changed node categories.</summary>
    public NodeHookEvents Events { get; init; }

    /// <summary>The user whose inbox changed.</summary>
    public long? RecipientId { get; init; }

    /// <summary>The user whose authority changed.</summary>
    public long? UserId { get; init; }

    /// <summary>The API key whose authority changed.</summary>
    public long? KeyId { get; init; }
}
