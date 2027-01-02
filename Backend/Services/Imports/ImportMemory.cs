using Backend.Models;
using Backend.Models.Imports;
using Backend.Services.Transactions;
using Pooshit.Json;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;

namespace Backend.Services.Imports;

/// <summary>
/// what earlier imports brought
/// </summary>
public class ImportMemory(IEntityManager database, UnitOfWorkRunner units) {
    readonly IEntityManager database = database;
    readonly UnitOfWorkRunner units = units;

    /// <summary>
    /// every node an import wrote
    /// </summary>
    /// <returns>the records by node number</returns>
    public async Task<Dictionary<long, ImportedNode>> Nodes() {
        Dictionary<long, ImportedNode> nodes = [];
        await foreach (ImportedNode node in database.Load<ImportedNode>().ExecuteEntitiesAsync())
            nodes[node.NodeId] = node;
        return nodes;
    }

    /// <summary>
    /// every link an import wrote
    /// </summary>
    /// <returns>the records</returns>
    public async Task<List<ImportedLink>> Links() {
        List<ImportedLink> links = [];
        await foreach (ImportedLink link in database.Load<ImportedLink>().ExecuteEntitiesAsync())
            links.Add(link);
        return links;
    }

    /// <summary>
    /// the last release of every part
    /// </summary>
    /// <param name="transaction">transaction to read in</param>
    /// <returns>one record per part</returns>
    public async Task<ImportedPart[]> Parts(Transaction transaction = null) {
        Metadata stored = await database.Load<Metadata>()
                                        .Where(m => m.Name == MetadataKeys.ImportedParts)
                                        .ExecuteEntityAsync(transaction);
        return stored == null ? [] : Json.Read<ImportedPart[]>(stored.Value);
    }

    /// <summary>
    /// refuses a package which is older than the release of its part imported before
    /// </summary>
    /// <param name="parts">the known parts</param>
    /// <param name="package">package to be imported</param>
    /// <exception cref="ArgumentException">the package is older</exception>
    public static void RequireNotOlder(ImportedPart[] parts, ImportPackage package) {
        ImportedPart known = Array.Find(parts, p => p.Part == package.Part);
        if (known != null && (known.ReleasedAt > package.ReleasedAt.Ticks || known.ReleasedAt == package.ReleasedAt.Ticks && known.Release != package.Release))
            throw new ArgumentException("older_release: this part was already imported with a later or another release of the same time");
    }

    /// <summary>
    /// notes the release of a part before anything of it is written
    /// </summary>
    /// <param name="package">package to be imported</param>
    public Task NoteRelease(ImportPackage package) => units.RunAsync<bool>(async work => {
        ImportedPart[] parts = await Parts(work.Transaction);
        RequireNotOlder(parts, package);
        if (parts.Any(p => p.Part == package.Part && p.Release == package.Release))
            return false;

        ImportedPart release = new() { Part = package.Part, ReleasedAt = package.ReleasedAt.Ticks, Release = package.Release };
        string value = Json.WriteString(parts.Where(p => p.Part != package.Part).Append(release).ToArray());
        await database.Delete<Metadata>().Where(m => m.Name == MetadataKeys.ImportedParts).ExecuteAsync(work.Transaction);
        await database.Insert<Metadata>()
                      .Columns(m => m.Name, m => m.Value)
                      .Values(MetadataKeys.ImportedParts, value)
                      .ExecuteAsync(work.Transaction);
        return true;
    }, serializable: true);
}
