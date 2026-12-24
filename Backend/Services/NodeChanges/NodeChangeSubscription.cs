using Backend.Models.Nodes;
using Backend.Services.ChangeStreams;

namespace Backend.Services.NodeChanges;

internal sealed class NodeChangeSubscription : ChangeSubscription {
    readonly NodeChangeFilter filter;
    readonly long? organizationId;

    internal NodeChangeSubscription(ChangeHub owner, string coverage, long keyId, long userId, bool admin, long? organizationId, NodeChangeFilter filter)
        : base(owner, coverage, keyId, userId) {
        Admin = admin;
        this.organizationId = organizationId;
        this.filter = filter;
    }

    internal bool Admin { get; }

    bool Selects(NodeChangeFact fact) => fact != null && fact.Readable(UserId, Admin, organizationId) &&
        ((fact.Id == filter.RootNodeId && filter.Id.Contains(fact.Id)) ||
         (fact.RootNodeId == filter.RootNodeId && (filter.Id.Length == 0 && filter.Type.Length == 0 || filter.Id.Contains(fact.Id) || filter.Type.Contains(fact.Type, StringComparer.Ordinal))));

    /// <inheritdoc />
    protected override void Select(ChangeRecord change) {
        NodeChangeFact after = change.After;
        long? id = (change.Before ?? after)?.Id;
        if (!id.HasValue)
            return;
        bool anchor = id == filter.RootNodeId || filter.Id.Contains(id.Value);
        if (anchor && (after == null || !after.Readable(UserId, Admin, organizationId) || id != filter.RootNodeId && after.RootNodeId != filter.RootNodeId)) {
            Close();
            return;
        }
        bool selectedBefore = Selects(change.Before);
        bool selectedAfter = Selects(after);
        if ((selectedBefore || selectedAfter) && (selectedBefore != selectedAfter || (change.Events & filter.Events) != 0))
            Invalidate();
    }
}
