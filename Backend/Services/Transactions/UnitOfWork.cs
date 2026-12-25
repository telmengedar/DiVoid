using Backend.Models.Nodes;
using Backend.Services.ChangeStreams;
using Backend.Services.NodeChanges;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;

namespace Backend.Services.Transactions;

/// <summary>One transaction attempt and the changes it records.</summary>
public sealed class UnitOfWork {
    readonly IEntityManager database;
    readonly IEnumerable<INodeChangeObserver> observers;
    readonly List<ChangeRecord> changes = [];

    internal UnitOfWork(IEntityManager database, Transaction transaction, IEnumerable<INodeChangeObserver> observers) {
        this.database = database;
        this.observers = observers;
        Transaction = transaction;
    }

    /// <summary>The open transaction of this attempt.</summary>
    public Transaction Transaction { get; }

    internal IReadOnlyList<ChangeRecord> Changes => changes;

    internal async Task RecordAsync(Node before, Node after, string linkChange = null) {
        NodeChange change = new(before, after, linkChange);
        NodeHookEvents events = change.Events;
        if (events != 0)
            changes.Add(new ChangeRecord { Before = await Fact(before), After = await Fact(after), Events = events });
        foreach (INodeChangeObserver observer in observers)
            await observer.ObserveAsync(this, change);
    }

    internal void RecordMessage(long recipientId) => changes.Add(new ChangeRecord { RecipientId = recipientId });

    internal void RecordAuthority(long? userId = null, long? keyId = null) => changes.Add(new ChangeRecord { UserId = userId, KeyId = keyId });

    async Task<NodeChangeFact> Fact(Node node) {
        if (node == null)
            return null;
        string type = await database.Load<NodeType>(row => row.Type).Where(row => row.Id == node.TypeId).ExecuteScalarAsync<string>(Transaction);
        return new NodeChangeFact {
            Id = node.Id, RootNodeId = node.RootNodeId, Type = type?.Length > NodeChangeFilter.TypeLimit ? null : type, OwnerId = node.OwnerId, Access = node.Access, OrganizationId = node.OrganizationId
        };
    }
}
