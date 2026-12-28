using Backend.Extensions;
using Backend.Models.Nodes;

namespace Backend.Services.NodeChanges;

/// <summary>One node change as observers see it inside its transaction.</summary>
/// <param name="Before">The node before the change, or null on create.</param>
/// <param name="After">The node after the change, or null on delete.</param>
/// <param name="LinkChange">The link change text, or null when no link changed.</param>
public sealed record NodeChange(Node Before, Node After, string LinkChange) {
    internal NodeHookEvents Events => Before == null || After == null
        ? NodeHookEvents.All
        : Changes().Aggregate((NodeHookEvents)0, (mask, change) => mask | change.Kind);

    internal List<(NodeHookEvents Kind, string Text)> Changes() {
        if (After == null)
            return [(0, $"Node #{Before.Id} deleted")];
        List<(NodeHookEvents Kind, string Text)> changes = [];
        if (Before.Status != After.Status)
            changes.Add((NodeHookEvents.Status, $"Status changed: {StatusText(Before.Status)} → {StatusText(After.Status)}"));
        if (Before.Name != After.Name)
            changes.Add((NodeHookEvents.Metadata, "Name changed"));
        if (Before.TypeId != After.TypeId)
            changes.Add((NodeHookEvents.Metadata, "Type changed"));
        if (Before.Severity != After.Severity)
            changes.Add((NodeHookEvents.Metadata, "Severity changed"));
        if (Before.Refinement != After.Refinement)
            changes.Add((NodeHookEvents.Metadata, "Refinement changed"));
        if (Before.RootNodeId != After.RootNodeId)
            changes.Add((NodeHookEvents.Metadata, "Root node changed"));
        if (Before.Substance != After.Substance)
            changes.Add((NodeHookEvents.Metadata, "Substance changed"));
        if (Before.SkipEmbedding != After.SkipEmbedding)
            changes.Add((NodeHookEvents.Metadata, "Embedding preference changed"));
        if (Before.OwnerId != After.OwnerId)
            changes.Add((NodeHookEvents.Metadata, "Owner changed"));
        if (Before.OrganizationId != After.OrganizationId)
            changes.Add((NodeHookEvents.Metadata, "Organization changed"));
        if (Before.Access != After.Access)
            changes.Add((NodeHookEvents.Metadata, "Access changed"));
        if (Before.X != After.X || Before.Y != After.Y)
            changes.Add((NodeHookEvents.Metadata, "Position changed"));
        if (Before.ContentType != After.ContentType || !(Before.Content ?? []).SequenceEqual(After.Content ?? []) ||
            (Before.Content == null) != (After.Content == null))
            changes.Add((NodeHookEvents.Content, "Content changed"));
        if (LinkChange != null)
            changes.Add((NodeHookEvents.Links, LinkChange));
        return changes;
    }

    static string StatusText(string status) => status == null ? "(unset)" : status.Length > 128 ? status.Truncate(127) + "…" : status;
}
