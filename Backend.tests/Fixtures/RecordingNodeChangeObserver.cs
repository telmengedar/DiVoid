using System.Collections.Concurrent;
using Backend.Models.Messages;
using Backend.Models.Nodes;
using Backend.Services.NodeChanges;
using Backend.Services.Transactions;
using Pooshit.Ocelot.Entities;

namespace Backend.tests.Fixtures;

/// <summary>A node observer that records each change and writes one marker message inside the change's transaction.</summary>
/// <param name="database">The application database.</param>
public sealed class RecordingNodeChangeObserver(IEntityManager database) : INodeChangeObserver {
    /// <summary>The subject of every marker message.</summary>
    public const string MarkerSubject = "observed-node-change";

    /// <summary>The node name whose link changes make the observer fail after writing its marker.</summary>
    public const string RejectedName = "observer-rejects-links";

    readonly ConcurrentQueue<NodeChange> changes = new();

    /// <summary>The observed changes in observation order.</summary>
    public NodeChange[] Changes => changes.ToArray();

    /// <inheritdoc />
    public async Task ObserveAsync(UnitOfWork work, NodeChange change) {
        changes.Enqueue(change);
        Node node = change.After ?? change.Before;
        await database.Insert<Message>().Columns(m => m.AuthorId, m => m.RecipientId, m => m.Subject, m => m.Body, m => m.CreatedAt)
            .Values(0L, node.OwnerId, MarkerSubject, node.Id.ToString(), DateTime.UtcNow).ExecuteAsync(work.Transaction);
        if (node.Name == RejectedName && change.LinkChange != null)
            throw new InvalidOperationException("The observer rejected the link change.");
    }
}
