using Backend.Services.Transactions;

namespace Backend.Services.NodeChanges;

/// <summary>Observes node changes inside the transaction that makes them.</summary>
public interface INodeChangeObserver {

    /// <summary>Handles one node change of a unit of work.</summary>
    /// <param name="work">The unit of work the change belongs to.</param>
    /// <param name="change">The recorded node change.</param>
    /// <returns>The asynchronous observation.</returns>
    Task ObserveAsync(UnitOfWork work, NodeChange change);
}
