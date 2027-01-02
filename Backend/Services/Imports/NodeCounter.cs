using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Info;

namespace Backend.Services.Imports;

/// <summary>
/// counter which numbers new nodes
/// </summary>
static class NodeCounter {

    /// <summary>
    /// id the next new node would get
    /// </summary>
    /// <param name="database">access to database</param>
    /// <returns>the next id</returns>
    internal static async Task<long> Read(IEntityManager database) {
        if (database.DBClient.DBInfo is PostgreInfo) {
            object sequence = await database.DBClient.ScalarAsync("SELECT pg_get_serial_sequence('node', 'id')");
            return Convert.ToInt64(await database.DBClient.ScalarAsync($"SELECT CASE WHEN is_called THEN last_value + 1 ELSE last_value END FROM {sequence}"));
        }

        return Convert.ToInt64(await database.DBClient.ScalarAsync("SELECT seq FROM sqlite_sequence WHERE name = 'node'")) + 1;
    }

    /// <summary>
    /// lets the next new node get <paramref name="next"/>
    /// </summary>
    /// <param name="database">access to database</param>
    /// <param name="next">id of the next new node</param>
    /// <param name="transaction">transaction of the change</param>
    internal static async Task Write(IEntityManager database, long next, Transaction transaction) {
        if (database.DBClient.DBInfo is PostgreInfo) {
            await database.DBClient.ScalarAsync(transaction, $"SELECT setval(pg_get_serial_sequence('node', 'id'), {next}, false)");
            return;
        }

        await database.DBClient.NonQueryAsync(transaction, "DELETE FROM sqlite_sequence WHERE name = 'node'");
        await database.DBClient.NonQueryAsync(transaction, $"INSERT INTO sqlite_sequence (name, seq) VALUES ('node', {next - 1})");
    }
}
