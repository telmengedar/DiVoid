using Backend.Services.NodeChanges;
using Backend.Services.Transactions;

namespace Backend.tests.Fixtures;

/// <summary>A node observer that runs a step while the observed change is written but not committed.</summary>
public sealed class NodeChangePreparedObserver : INodeChangeObserver {
    /// <summary>The optional step inside the open transaction.</summary>
    public Func<Task>? Observed { get; set; }

    /// <inheritdoc />
    public Task ObserveAsync(UnitOfWork work, NodeChange change) => Observed?.Invoke() ?? Task.CompletedTask;
}
