using Backend.Models.Nodes;
using Backend.Services.Nodes;

namespace Backend.Services.NodeChanges;

/// <summary>The published facts of a node which decide who may see its change.</summary>
internal sealed record NodeChangeFact {
    /// <summary>The node identifier.</summary>
    public long Id { get; init; }

    /// <summary>The direct root of the node.</summary>
    public long? RootNodeId { get; init; }

    /// <summary>The type name of the node, or null when no stream filter can name it.</summary>
    public string Type { get; init; }

    /// <summary>The owning user.</summary>
    public long OwnerId { get; init; }

    /// <summary>The access bits of the node.</summary>
    public NodeAccess Access { get; init; }

    /// <summary>The owning organization.</summary>
    public long? OrganizationId { get; init; }

    internal bool Readable(long userId, bool admin, long? userOrganizationId) =>
        NodeAuthorization.IsAllowed(OwnerId, Access, OrganizationId, userId, admin, userOrganizationId);
}
