using System.Reflection;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;

namespace Backend.tests.Fixtures;

/// <summary>Forwards the real entity manager and runs one action inside the next transaction it opens.</summary>
public class TeamsClaimRevocation : DispatchProxy {
    IEntityManager inner = null!;
    Action<Transaction>? pending;

    /// <summary>Whether the action still waits for a transaction.</summary>
    public bool Pending => pending != null;

    /// <summary>Creates the forwarding entity manager.</summary>
    /// <param name="manager">The actual isolated persistence manager.</param>
    /// <param name="revocation">The controlling fixture.</param>
    /// <returns>The forwarding manager.</returns>
    public static IEntityManager Wrap(IEntityManager manager, out TeamsClaimRevocation revocation) {
        IEntityManager proxy = Create<IEntityManager, TeamsClaimRevocation>();
        revocation = (TeamsClaimRevocation)(object)proxy;
        revocation.inner = manager;
        return proxy;
    }

    /// <summary>Arranges an action for the next transaction.</summary>
    /// <param name="action">The work done with the opened transaction.</param>
    public void OnNextTransaction(Action<Transaction> action) => pending = action;

    /// <inheritdoc />
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) {
        object? result = targetMethod!.Invoke(inner, BindingFlags.DoNotWrapExceptions, null, args, null);
        if (result is Transaction transaction)
            Interlocked.Exchange(ref pending, null)?.Invoke(transaction);
        return result;
    }
}
