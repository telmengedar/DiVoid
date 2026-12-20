using Backend.Models.Messages;
using Backend.Models.Nodes;
using Backend.Models.Users;
using Backend.Services.Messages;
using Backend.Services.NodeChanges;
using Backend.Services.Transactions;
using Pooshit.Ocelot.Entities;

namespace Backend.Services.Nodes;

class NodeHookNotifier(IEntityManager database, MessageService messages) : INodeChangeObserver {
    readonly IEntityManager database = database;
    readonly MessageService messages = messages;

    /// <inheritdoc />
    public async Task ObserveAsync(UnitOfWork work, NodeChange change) {
        if (change.Before == null)
            return;
        Node before = change.Before;
        Node after = change.After;
        List<(NodeHookEvents Kind, string Text)> changes = change.Changes();
        if (changes.Count == 0)
            return;
        NodeHookEvents kinds = changes.Aggregate((NodeHookEvents)0, (mask, item) => mask | item.Kind);
        bool endsSubscription = after == null || before.OwnerId != after.OwnerId || before.Access != after.Access || before.OrganizationId != after.OrganizationId;
        NodeHookEvents selection = endsSubscription ? NodeHookEvents.All : kinds;
        long nodeId = before.Id;
        List<NodeHook> hooks = [];
        await foreach (NodeHook hook in database.Load<NodeHook>().Where(h => h.NodeId == nodeId && (h.Events & selection) != 0).ExecuteEntitiesAsync(work.Transaction))
            hooks.Add(hook);
        foreach (NodeHook hook in hooks) {
            User user = await database.Load<User>(u => u.Id, u => u.Enabled, u => u.Permissions, u => u.OrganizationId)
                                      .Where(u => u.Id == hook.UserId).ExecuteEntityAsync(work.Transaction);
            bool readableBefore = NodeAuthorization.CanRead(before, user);
            bool readableAfter = NodeAuthorization.CanRead(after, user);
            if (!readableBefore && !readableAfter)
                continue;
            if ((hook.Events & kinds) == 0 && !(readableBefore && !readableAfter))
                continue;
            string body = after != null && !readableAfter
                ? $"Access changed for node #{nodeId}."
                : $"Node #{nodeId}:\n" + string.Join("\n", changes.Select(item => item.Text));
            await messages.Insert(0L, new MessageDetails { RecipientId = hook.UserId, Subject = $"[{hook.Tag}] Node #{nodeId} changed", Body = body }, work.Transaction);
        }
    }
}
