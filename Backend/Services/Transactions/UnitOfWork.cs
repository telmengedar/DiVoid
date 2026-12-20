using Backend.Models.Nodes;
using Backend.Services.NodeChanges;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;

namespace Backend.Services.Transactions;

/// <summary>One transaction attempt and the changes it records.</summary>
public sealed class UnitOfWork {
    readonly IEntityManager database;
    readonly IEnumerable<INodeChangeObserver> observers;
    readonly List<NodeChangeDelta> changes = [];

    internal UnitOfWork(IEntityManager database, Transaction transaction, IEnumerable<INodeChangeObserver> observers) {
        this.database = database;
        this.observers = observers;
        Transaction = transaction;
    }

    /// <summary>The open transaction of this attempt.</summary>
    public Transaction Transaction { get; }

    internal IReadOnlyList<NodeChangeDelta> Changes => changes;

    internal long? UserId { get; private set; }

    internal long? KeyId { get; private set; }

    internal async Task RecordAsync(Node before, Node after, string linkChange = null) {
        NodeChange change = new(before, after, linkChange);
        NodeHookEvents events = change.Events;
        if (events != 0)
            changes.Add(new NodeChangeDelta(await Fact(before), await Fact(after), events));
        foreach (INodeChangeObserver observer in observers)
            await observer.ObserveAsync(this, change);
    }

    internal void RecordAuthority(long? userId = null, long? keyId = null) {
        UserId = userId;
        KeyId = keyId;
    }

    async Task<NodeChangeFact> Fact(Node node) {
        if (node == null)
            return null;
        string type = await database.Load<NodeType>(row => row.Type).Where(row => row.Id == node.TypeId).ExecuteScalarAsync<string>(Transaction);
        return new NodeChangeFact(node.Id, node.RootNodeId, type, node.OwnerId, node.Access, node.OrganizationId);
    }
}
