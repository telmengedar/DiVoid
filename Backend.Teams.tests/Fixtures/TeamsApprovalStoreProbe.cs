using System.Reflection;
using Pooshit.Ocelot.Clients;

namespace Backend.tests.Fixtures;

/// <summary>Counts protected-store SQL operations without changing the real database execution.</summary>
public class TeamsApprovalStoreProbe : DispatchProxy {
    IDBClient inner = null!;
    int calls;

    /// <summary>The protected-store operation count.</summary>
    public int Calls => calls;

    /// <summary>Whether to reject approval row updates at the persistence boundary.</summary>
    public bool FailApprovalUpdates { get; set; }

    /// <summary>Creates a forwarding database client with protected-store observation.</summary>
    /// <param name="client">The actual isolated database client.</param>
    /// <returns>The observed client.</returns>
    public static IDBClient Wrap(IDBClient client) {
        IDBClient result = Create<IDBClient, TeamsApprovalStoreProbe>();
        ((TeamsApprovalStoreProbe)(object)result).inner = client;
        return result;
    }

    /// <inheritdoc />
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) {
        if (args?.OfType<string>().Any(sql => sql.Contains("teamsapprovalrequest", StringComparison.OrdinalIgnoreCase)) == true)
            Interlocked.Increment(ref calls);
        if (FailApprovalUpdates && args?.OfType<string>().Any(sql => sql.TrimStart().StartsWith("UPDATE", StringComparison.OrdinalIgnoreCase) && sql.Contains("teamsapprovalrequest", StringComparison.OrdinalIgnoreCase)) == true)
            throw new IOException("Synthetic approval persistence failure.");
        return targetMethod!.Invoke(inner, args);
    }
}
