using Backend.Services.NodeChanges;
using Backend.Services.Transactions;

namespace Backend.tests.Fixtures;

/// <summary>
/// keeps every node change a unit of work records
/// </summary>
public sealed class RecordingObserver : INodeChangeObserver {

    /// <summary>
    /// the recorded changes in order
    /// </summary>
    public List<NodeChange> Changes { get; } = [];

    /// <inheritdoc />
    public Task ObserveAsync(UnitOfWork work, NodeChange change) {
        Changes.Add(change);
        return Task.CompletedTask;
    }
}
