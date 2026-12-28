using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Info;

namespace Backend.Init;

/// <summary>Serializes schema initialization, guide imports, key provisioning and home node claims across processes.</summary>
internal static class SchemaLock {
    /// <summary>Holds the lock until <paramref name="transaction"/> ends.</summary>
    /// <param name="database">The application database.</param>
    /// <param name="transaction">The transaction owning the lock.</param>
    /// <returns>The asynchronous acquisition.</returns>
    internal static Task AcquireAsync(IEntityManager database, Transaction transaction) => database.DBClient.DBInfo is PostgreInfo
        ? database.DBClient.NonQueryAsync(transaction, "SELECT pg_advisory_xact_lock(1145656911,34331)") : Task.CompletedTask;
}
