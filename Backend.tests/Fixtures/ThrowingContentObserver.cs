using Backend.Services.NodeChanges;
using Backend.Services.Transactions;

namespace Backend.tests.Fixtures;

/// <summary>
/// node observer which fails the unit of work that writes content to a node
/// </summary>
public sealed class ThrowingContentObserver : INodeChangeObserver {

    /// <inheritdoc />
    public Task ObserveAsync(UnitOfWork work, NodeChange change) => change.After?.ContentType != null
        ? throw new InvalidOperationException("The observer rejected the content.")
        : Task.CompletedTask;
}
