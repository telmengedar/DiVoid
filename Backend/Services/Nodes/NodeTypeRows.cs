using Backend.Models.Nodes;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Entities.Operations;

namespace Backend.Services.Nodes;

/// <summary>
/// rows of the node type table
/// </summary>
static class NodeTypeRows {

    /// <summary>
    /// resolves a type name to its <see cref="NodeType"/> id, creating the row if it does not exist; a blank name is the untyped row
    /// </summary>
    /// <param name="database">access to database</param>
    /// <param name="type">type name</param>
    /// <param name="transaction">transaction of all operations</param>
    /// <returns>id of the type row</returns>
    internal static async Task<long> ResolveOrCreate(IEntityManager database, string type, Transaction transaction) {
        string normalized = string.IsNullOrWhiteSpace(type) ? null : type;

        LoadOperation<NodeType> lookup = normalized == null
            ? database.Load<NodeType>(t => t.Id).Where(t => t.Type == null)
            : database.Load<NodeType>(t => t.Id).Where(t => t.Type == normalized);
        long? existing = await lookup.ExecuteScalarAsync<long?>(transaction);
        if (existing.HasValue)
            return existing.Value;

        return await database.Insert<NodeType>()
                             .Columns(n => n.Type)
                             .Values(normalized)
                             .ReturnID()
                             .ExecuteAsync(transaction);
    }
}
