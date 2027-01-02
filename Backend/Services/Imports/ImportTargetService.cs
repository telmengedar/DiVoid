using Backend.Models;
using Backend.Models.Imports;
using Backend.Models.Nodes;
using Backend.Models.Users;
using Backend.Services.Transactions;
using Pooshit.Json;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Schemas;
using Pooshit.Ocelot.Tokens;

namespace Backend.Services.Imports;

/// <summary>
/// decides which database accepts imports
/// </summary>
public class ImportTargetService(IEntityManager database, UnitOfWorkRunner units) {
    readonly IEntityManager database = database;
    readonly UnitOfWorkRunner units = units;

    /// <summary>
    /// refuses a database which holds a node or a link; works before the schema exists and writes nothing
    /// </summary>
    /// <exception cref="ArgumentException">the database is not empty</exception>
    public async Task RequireEmpty() {
        SchemaService schema = new(database.DBClient);
        bool nodes = await schema.ExistsSchema<Node>(null) && await database.Load<Node>(DB.Count()).ExecuteScalarAsync<long>() > 0;
        bool links = await schema.ExistsSchema<NodeLink>(null) && await database.Load<NodeLink>(DB.Count()).ExecuteScalarAsync<long>() > 0;
        if (nodes || links)
            throw new ArgumentException("not_empty: the database holds nodes or links, only an empty one can be prepared for an import");
    }

    /// <summary>
    /// mark of the prepared database; works before the schema exists and writes nothing
    /// </summary>
    /// <returns>the stored mark</returns>
    /// <exception cref="ArgumentException">the database was never prepared</exception>
    public async Task<ImportTargetMark> RequirePrepared() {
        SchemaService schema = new(database.DBClient);
        Metadata stored = await schema.ExistsSchema<Metadata>(null)
            ? await database.Load<Metadata>().Where(m => m.Name == MetadataKeys.ImportTarget).ExecuteEntityAsync()
            : null;
        return stored == null
            ? throw new ArgumentException("not_prepared: the database was not prepared for an import with prepare-import")
            : Json.Read<ImportTargetMark>(stored.Value);
    }

    /// <summary>
    /// marks the empty database as an import target, replacing an earlier mark
    /// </summary>
    /// <param name="mark">first id of new nodes and owners of imported nodes</param>
    /// <exception cref="ArgumentException">the mark is invalid, names an unknown user or the database is not empty</exception>
    public Task Prepare(ImportTargetMark mark) {
        if (mark.FirstNewId <= 1)
            throw new ArgumentException("first_new_id: the first new id has to be above 1");
        if (mark.Owners.DistinctBy(o => o.OldId).Count() != mark.Owners.Length)
            throw new ArgumentException("owner_twice: an old owner id is mapped more than once");

        return units.RunAsync<bool>(async work => {
            await RequireUsers(mark, work.Transaction);
            if (await database.Load<Node>(DB.Count()).ExecuteScalarAsync<long>(work.Transaction) > 0)
                throw new ArgumentException("not_empty: the database holds nodes, only an empty one can be prepared for an import");

            await NodeCounter.Write(database, mark.FirstNewId, work.Transaction);
            await database.Delete<Metadata>().Where(m => m.Name == MetadataKeys.ImportTarget).ExecuteAsync(work.Transaction);
            await database.Insert<Metadata>()
                          .Columns(m => m.Name, m => m.Value)
                          .Values(MetadataKeys.ImportTarget, Json.WriteString(mark))
                          .ExecuteAsync(work.Transaction);
            return true;
        }, serializable: true);
    }

    /// <summary>
    /// refuses a mark which no longer fits the database
    /// </summary>
    /// <param name="mark">mark of the database</param>
    /// <exception cref="ArgumentException">a user is gone or the node counter fell below the first new id</exception>
    public async Task RequireUsable(ImportTargetMark mark) {
        await RequireUsers(mark, null);
        if (await NodeCounter.Read(database) < mark.FirstNewId)
            throw new ArgumentException("counter_below: the next new node would get a number below the first new id");
    }

    async Task RequireUsers(ImportTargetMark mark, Transaction transaction) {
        List<long> missing = [];
        foreach (long userId in mark.Owners.Select(o => o.NewId).Append(mark.DefaultOwner).Distinct().Order()) {
            if (await database.Load<User>(DB.Count()).Where(u => u.Id == userId).ExecuteScalarAsync<long>(transaction) == 0)
                missing.Add(userId);
        }

        if (missing.Count > 0)
            throw new ArgumentException($"unknown_user: no user with id {string.Join(", ", missing)}");
    }
}
