using Backend.Models.Messages;
using Backend.Models.Nodes;
using Backend.Models.Users;
using Backend.Services.Messages;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;

namespace Backend.Services.Nodes;

class NodeHookNotifier(IEntityManager database, MessageService messages) {
    readonly IEntityManager database = database;
    readonly MessageService messages = messages;

    internal static List<(NodeHookEvents Kind, string Text)> Changes(Node before, Node after) {
        List<(NodeHookEvents Kind, string Text)> changes = [];
        if (after == null)
            return [(0, $"Node #{before.Id} deleted")];
        if (before.Status != after.Status)
            changes.Add((NodeHookEvents.Status, $"Status changed: {StatusText(before.Status)} → {StatusText(after.Status)}"));
        if (before.Name != after.Name)
            changes.Add((NodeHookEvents.Metadata, "Name changed"));
        if (before.TypeId != after.TypeId)
            changes.Add((NodeHookEvents.Metadata, "Type changed"));
        if (before.Severity != after.Severity)
            changes.Add((NodeHookEvents.Metadata, "Severity changed"));
        if (before.Refinement != after.Refinement)
            changes.Add((NodeHookEvents.Metadata, "Refinement changed"));
        if (before.RootNodeId != after.RootNodeId)
            changes.Add((NodeHookEvents.Metadata, "Root node changed"));
        if (before.Substance != after.Substance)
            changes.Add((NodeHookEvents.Metadata, "Substance changed"));
        if (before.SkipEmbedding != after.SkipEmbedding)
            changes.Add((NodeHookEvents.Metadata, "Embedding preference changed"));
        if (before.OwnerId != after.OwnerId)
            changes.Add((NodeHookEvents.Metadata, "Owner changed"));
        if (before.OrganizationId != after.OrganizationId)
            changes.Add((NodeHookEvents.Metadata, "Organization changed"));
        if (before.Access != after.Access)
            changes.Add((NodeHookEvents.Metadata, "Access changed"));
        if (before.X != after.X || before.Y != after.Y)
            changes.Add((NodeHookEvents.Metadata, "Position changed"));
        if (before.ContentType != after.ContentType || !(before.Content ?? []).SequenceEqual(after.Content ?? []) ||
            (before.Content == null) != (after.Content == null))
            changes.Add((NodeHookEvents.Content, "Content changed"));
        return changes;
    }

    static string StatusText(string status) => status == null ? "(unset)" : status.Length > 128 ? status[..127] + "…" : status;

    internal async Task Notify(Transaction transaction, Node before, Node after, string edgeChange) {
        List<(NodeHookEvents Kind, string Text)> changes = Changes(before, after);
        if (edgeChange != null)
            changes.Add((NodeHookEvents.Links, edgeChange));
        if (changes.Count == 0)
            return;
        NodeHookEvents kinds = changes.Aggregate((NodeHookEvents)0, (mask, change) => mask | change.Kind);
        bool endsSubscription = after == null || before.OwnerId != after.OwnerId || before.Access != after.Access || before.OrganizationId != after.OrganizationId;
        NodeHookEvents selection = endsSubscription ? NodeHookEvents.All : kinds;
        long nodeId = before.Id;
        List<NodeHook> hooks = [];
        await foreach (NodeHook hook in database.Load<NodeHook>().Where(h => h.NodeId == nodeId && (h.Events & selection) != 0).ExecuteEntitiesAsync(transaction))
            hooks.Add(hook);
        foreach (NodeHook hook in hooks) {
            User user = await database.Load<User>(u => u.Id, u => u.Enabled, u => u.Permissions, u => u.OrganizationId)
                                      .Where(u => u.Id == hook.UserId).ExecuteEntityAsync(transaction);
            bool readableBefore = NodeAuthorization.CanRead(before, user);
            bool readableAfter = NodeAuthorization.CanRead(after, user);
            if (!readableBefore && !readableAfter)
                continue;
            if ((hook.Events & kinds) == 0 && !(readableBefore && !readableAfter))
                continue;
            string body = after != null && !readableAfter
                ? $"Access changed for node #{nodeId}."
                : $"Node #{nodeId}:\n" + string.Join("\n", changes.Select(change => change.Text));
            await messages.Insert(0L, new MessageDetails { RecipientId = hook.UserId, Subject = $"[{hook.Tag}] Node #{nodeId} changed", Body = body }, transaction);
        }
    }
}
