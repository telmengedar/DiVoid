using Backend.Models.Imports;
using Backend.Models.Nodes;
using Backend.Services.Transactions;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Tokens;

namespace Backend.Services.Imports;

/// <summary>
/// reads and writes the links of an import
/// </summary>
public class LinkImporter(IEntityManager database, UnitOfWorkRunner units, NodeImporter nodes) {
    readonly IEntityManager database = database;
    readonly UnitOfWorkRunner units = units;
    readonly NodeImporter nodes = nodes;

    /// <summary>
    /// decides for the link of a pair whose ends are there, without writing
    /// </summary>
    /// <param name="link">link of the package</param>
    /// <param name="releasedAt">release time of the package</param>
    /// <returns>what to do, and whether link or memory have to be written for it</returns>
    public async Task<(ImportAction Action, bool Due)> Compare(PackageLink link, DateTime releasedAt) {
        (ImportAction action, _, _, bool due) = await Decide(link, releasedAt, null);
        return (action, due);
    }

    /// <summary>
    /// decides for one link again under a lock and writes it in one unit of work
    /// </summary>
    /// <param name="link">link of the package</param>
    /// <param name="releasedAt">release time of the package</param>
    /// <returns>what was done</returns>
    /// <exception cref="InvalidOperationException">the link read back differs</exception>
    public Task<ImportAction> Write(PackageLink link, DateTime releasedAt) => units.RunAsync(async work => {
        Transaction transaction = work.Transaction;
        long source = link.SourceId, target = link.TargetId;
        foreach (long end in new[] { source, target }.Order())
            await database.Update<Node>().Set(n => n.LastUpdate == n.LastUpdate).Where(n => n.Id == end).ExecuteAsync(transaction);

        (Node sourceNode, _) = await nodes.Load(source, transaction);
        (Node targetNode, _) = await nodes.Load(target, transaction);
        if (sourceNode == null || targetNode == null)
            return ImportAction.DeletedHere;

        (ImportAction action, NodeLink here, ImportedLink memory, bool due) = await Decide(link, releasedAt, transaction);
        if (!due)
            return action;

        if (action is ImportAction.Create or ImportAction.Update) {
            await database.Delete<NodeLink>()
                          .Where(l => l.SourceId == source && l.TargetId == target || l.SourceId == target && l.TargetId == source)
                          .ExecuteAsync(transaction);
            await database.Insert<NodeLink>()
                          .Columns(l => l.SourceId, l => l.TargetId, l => l.LinkType, l => l.Context)
                          .Values(source, target, link.LinkType, link.Context)
                          .ExecuteAsync(transaction);

            NodeLink written = await Load(source, target, transaction);
            if (written == null || Fingerprint(written.SourceId, written.TargetId, written.LinkType, written.Context) != Fingerprint(link))
                throw new InvalidOperationException("the link read back differs from the package");

            string change = here == null ? "Link added" : "Link changed";
            await work.RecordAsync(sourceNode, sourceNode, change);
            await work.RecordAsync(targetNode, targetNode, change);
        }

        if (memory != null)
            await database.Delete<ImportedLink>()
                          .Where(l => l.SourceId == source && l.TargetId == target || l.SourceId == target && l.TargetId == source)
                          .ExecuteAsync(transaction);
        await database.Insert<ImportedLink>()
                      .Columns(l => l.SourceId, l => l.TargetId, l => l.LinkType, l => l.Context, l => l.ReleasedAt)
                      .Values(source, target, link.LinkType, link.Context, releasedAt.Ticks)
                      .ExecuteAsync(transaction);
        return action;
    }, serializable: true);

    async Task<(ImportAction Action, NodeLink Here, ImportedLink Memory, bool Due)> Decide(PackageLink link, DateTime releasedAt, Transaction transaction) {
        long source = link.SourceId, target = link.TargetId;
        NodeLink here = await Load(source, target, transaction);
        ImportedLink memory = await database.Load<ImportedLink>()
                                            .Where(l => l.SourceId == source && l.TargetId == target || l.SourceId == target && l.TargetId == source)
                                            .ExecuteEntityAsync(transaction);
        ImportAction action = ImportDecision.Of(
            memory == null ? null : Fingerprint(memory.SourceId, memory.TargetId, memory.LinkType, memory.Context),
            here == null ? null : Fingerprint(here.SourceId, here.TargetId, here.LinkType, here.Context),
            Fingerprint(link));

        bool later = memory != null && releasedAt.Ticks > memory.ReleasedAt;
        if (memory != null && here != null && !later)
            action = KeepNewer(action, releasedAt.Ticks < memory.ReleasedAt);

        bool due = action is ImportAction.Create or ImportAction.Adopt or ImportAction.Refresh or ImportAction.Update
                   || action == ImportAction.Unchanged && later;
        return (action, here, memory, due);
    }

    static ImportAction KeepNewer(ImportAction action, bool older) => action switch {
        ImportAction.Unchanged or ImportAction.Refresh => ImportAction.Unchanged,
        ImportAction.ChangedHere => ImportAction.ChangedHere,
        _ => older ? ImportAction.Older : ImportAction.Conflict
    };

    Task<NodeLink> Load(long source, long target, Transaction transaction) =>
        database.Load<NodeLink>(l => l.SourceId, l => l.TargetId, l => l.LinkType, l => l.Context)
                .Where(l => l.SourceId == source && l.TargetId == target || l.SourceId == target && l.TargetId == source)
                .ExecuteEntityAsync(transaction);

    static string Fingerprint(PackageLink link) => Fingerprint(link.SourceId, link.TargetId, link.LinkType, link.Context);

    static string Fingerprint(long source, long target, LinkType type, string context) =>
        $"{source}>{target} {(int)type} {(context == null ? "" : "=" + context)}";
}
