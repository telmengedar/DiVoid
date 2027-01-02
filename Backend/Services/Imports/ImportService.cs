using Backend.Models.Imports;
using Backend.Models.Nodes;
using Backend.Services.Embeddings;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Expressions;
using Pooshit.Ocelot.Fields;
using Pooshit.Ocelot.Info;
using Pooshit.Ocelot.Tokens;

namespace Backend.Services.Imports;

/// <summary>
/// brings a released package into this instance
/// </summary>
public class ImportService(IEntityManager database, ImportTargetService target, PackageReader reader, ImportMemory memory, NodeImporter nodeImporter, LinkImporter linkImporter) {
    readonly IEntityManager database = database;
    readonly ImportTargetService target = target;
    readonly PackageReader reader = reader;
    readonly ImportMemory memory = memory;
    readonly NodeImporter nodeImporter = nodeImporter;
    readonly LinkImporter linkImporter = linkImporter;

    /// <summary>
    /// checks a package completely and then writes it
    /// </summary>
    /// <param name="folder">folder of the package</param>
    /// <param name="release">checksum of the release mark</param>
    /// <param name="check">whether nothing is to be written</param>
    /// <returns>what was done, or would be done</returns>
    /// <exception cref="ArgumentException">the database or the package is refused, nothing was written</exception>
    public async Task<ImportReport> Run(string folder, string release, bool check) {
        ImportTargetMark mark = await target.RequirePrepared();
        ImportPackage package = reader.Read(folder, release, mark.FirstNewId, database.DBClient.DBInfo is PostgreInfo);
        await target.RequireUsable(mark);

        Dictionary<long, ImportedNode> known = await memory.Nodes();
        ImportedPart[] parts = await memory.Parts();
        ImportMemory.RequireNotOlder(parts, package);

        (Dictionary<long, ImportAction> actions, List<long> withoutVector) = await CompareNodes(package, mark, known);

        ImportReport report = new() {
            Part = package.Part,
            Nodes = new() { InPackage = package.Nodes.Length },
            Links = new() { InPackage = package.Links.Length },
            MissingJudged = !package.Partial,
            WithoutVector = withoutVector,
            NewPart = new() { First = parts.All(p => p.Part != package.Part), KnownParts = parts.Select(p => p.Part).Order().ToArray() }
        };

        if (!check)
            await memory.NoteRelease(package);

        await ImportNodes(package, mark, known, actions, check, report);
        await ImportLinks(package, known, actions, check, report);
        await FindGone(package, known, report);
        return report;
    }

    async Task<(Dictionary<long, ImportAction> Actions, List<long> WithoutVector)> CompareNodes(ImportPackage package, ImportTargetMark mark, Dictionary<long, ImportedNode> known) {
        HashSet<long> released = package.Nodes.Select(n => n.Id).ToHashSet();
        Dictionary<long, ImportAction> actions = [];
        HashSet<long> unvectored = await Unvectored(released.ToArray());
        List<long> withoutVector = [];
        PackageProblems problems = new();

        foreach (PackageNode listed in package.Nodes) {
            Node node = Resolve(package, listed, mark, released, known);
            string fingerprint = NodeFingerprint.Of(node, listed.Type);
            (Node here, string type) = await nodeImporter.Load(listed.Id);
            ImportedNode record = known.GetValueOrDefault(listed.Id);

            if (record == null && here != null)
                problems.Add("number_taken", listed.Id);
            else if (record != null && record.Created.Ticks != listed.Created.Ticks)
                problems.Add("other_source", listed.Id);
            else if (record != null && record.Part != package.Part && record.Fingerprint != fingerprint)
                problems.Add("other_part", listed.Id);

            ImportAction action = ImportDecision.Of(record?.Fingerprint, here == null ? null : NodeFingerprint.Of(here, type), fingerprint);
            actions[listed.Id] = action;

            bool needsVector = action switch {
                ImportAction.Create => Embeddable(node),
                ImportAction.Update => Embeddable(node) && (unvectored.Contains(listed.Id) || NodeImporter.StalesVector(here, node)),
                ImportAction.DeletedHere => false,
                _ => unvectored.Contains(listed.Id) && Embeddable(here)
            };
            if (needsVector)
                withoutVector.Add(listed.Id);
        }

        problems.Refuse();
        return (actions, withoutVector);
    }

    static bool Embeddable(Node node) =>
        !node.SkipEmbedding && (!string.IsNullOrEmpty(node.Name) || node.Content != null && TextContentTypePredicate.IsText(node.ContentType));

    async Task<HashSet<long>> Unvectored(long[] ids) {
        HashSet<long> unvectored = [];
        await foreach (Node node in database.Load<Node>(n => n.Id).Where(n => n.Id.In(ids) && n.Embedding == null).ExecuteEntitiesAsync())
            unvectored.Add(node.Id);
        return unvectored;
    }

    async Task FindGone(ImportPackage package, Dictionary<long, ImportedNode> known, ImportReport report) {
        HashSet<long> released = package.Nodes.Select(n => n.Id).ToHashSet();
        HashSet<long> present = await Present(known.Keys.ToArray());
        report.Withdrawn = package.LeftOut.Where(present.Contains).Order().ToList();
        if (package.Partial)
            return;

        report.MissingInSource.Nodes = known.Values.Where(n => n.Part == package.Part && !released.Contains(n.NodeId) && !package.LeftOut.Contains(n.NodeId))
                                            .Select(n => n.NodeId)
                                            .Order()
                                            .ToList();

        HashSet<(long, long)> listed = package.Links.Concat(package.BorderLinks).Select(l => Unordered(l.SourceId, l.TargetId)).ToHashSet();
        bool There(long end) => released.Contains(end)
                                || present.Contains(end) && known[end].Part != package.Part && !package.LeftOut.Contains(end);
        report.MissingInSource.Links = (await memory.Links())
                                       .Where(l => (released.Contains(l.SourceId) || released.Contains(l.TargetId)) && There(l.SourceId) && There(l.TargetId))
                                       .Where(l => l.ReleasedAt < package.ReleasedAt.Ticks && !listed.Contains(Unordered(l.SourceId, l.TargetId)))
                                       .Select(l => new ImportPair { SourceId = l.SourceId, TargetId = l.TargetId })
                                       .OrderBy(l => l.SourceId)
                                       .ThenBy(l => l.TargetId)
                                       .ToList();
    }

    static (long, long) Unordered(long first, long second) => (Math.Min(first, second), Math.Max(first, second));

    async Task ImportNodes(ImportPackage package, ImportTargetMark mark, Dictionary<long, ImportedNode> known, Dictionary<long, ImportAction> actions, bool check, ImportReport report) {
        HashSet<long> released = package.Nodes.Select(n => n.Id).ToHashSet();
        Dictionary<(long Old, long New, bool Defaulted), int> owners = [];

        foreach (PackageNode listed in package.Nodes) {
            Node node;
            ImportAction action = actions[listed.Id];
            try {
                node = Resolve(package, listed, mark, released, known);
                if (!check && action is ImportAction.Create or ImportAction.Update or ImportAction.Refresh)
                    action = await nodeImporter.Write(package.Part, node, listed.Type);
            } catch (Exception ex) {
                ex.Data[ImportError.Subject] = $"node {listed.Id}";
                throw;
            }

            Count(report.Nodes, action, listed.Id, report.ChangedHere.Nodes, report.Conflicts.Nodes, report.DeletedHere.Nodes);

            bool defaulted = mark.Owners.All(o => o.OldId != listed.OwnerId);
            (long, long, bool) owner = (listed.OwnerId, node.OwnerId, defaulted);
            owners[owner] = owners.GetValueOrDefault(owner) + 1;
            if (defaulted && listed.Access == NodeAccess.None)
                report.PrivateOnDefaultOwner.Add(listed.Id);
            if (listed.RootNodeId is { } root && node.RootNodeId == null)
                report.EmptiedRoots.Add(new() { Node = listed.Id, Root = root });
            if (listed.OrganizationId != null)
                report.DroppedOrganizations.Add(listed.Id);
        }

        report.Owners = owners.Select(o => new OwnerUse { OldId = o.Key.Old, NewId = o.Key.New, Defaulted = o.Key.Defaulted, Nodes = o.Value })
                              .OrderBy(o => o.OldId)
                              .ToList();
    }

    async Task ImportLinks(ImportPackage package, Dictionary<long, ImportedNode> known, Dictionary<long, ImportAction> actions, bool check, ImportReport report) {
        HashSet<long> present = await Present(package.Links.Concat(package.BorderLinks).SelectMany(l => new[] { l.SourceId, l.TargetId }).Distinct().ToArray());
        if (check)
            present.UnionWith(actions.Where(a => a.Value == ImportAction.Create).Select(a => a.Key));

        List<PackageLink> candidates = [.. package.Links];
        foreach (PackageLink link in package.BorderLinks) {
            long outer = actions.ContainsKey(link.SourceId) ? link.TargetId : link.SourceId;
            if (known.ContainsKey(outer) && present.Contains(outer) && !package.LeftOut.Contains(outer))
                candidates.Add(link);
            else report.DroppedLinks.Add(Pair(link));
        }

        foreach (PackageLink link in candidates) {
            ImportAction action = ImportAction.DeletedHere;
            if (present.Contains(link.SourceId) && present.Contains(link.TargetId)) {
                (action, bool due) = await linkImporter.Compare(link, package.ReleasedAt);
                if (!check && due) {
                    try {
                        action = await linkImporter.Write(link, package.ReleasedAt);
                    } catch (Exception ex) {
                        ex.Data[ImportError.Subject] = $"link {link.SourceId}-{link.TargetId}";
                        throw;
                    }
                }
            }

            if (action == ImportAction.Older)
                report.OlderLinks.Add(Pair(link));
            else Count(report.Links, action, Pair(link), report.ChangedHere.Links, report.Conflicts.Links, report.DeletedHere.Links);
        }
    }

    async Task<HashSet<long>> Present(long[] ids) {
        HashSet<long> present = [];
        await foreach (Node node in database.Load<Node>(n => n.Id).Where(n => n.Id.In(ids)).ExecuteEntitiesAsync())
            present.Add(node.Id);
        return present;
    }

    static ImportPair Pair(PackageLink link) => new() { SourceId = link.SourceId, TargetId = link.TargetId };

    static void Count<T>(ImportCounts counts, ImportAction action, T subject, List<T> changedHere, List<T> conflicts, List<T> deletedHere) {
        switch (action) {
            case ImportAction.Create:
                counts.Created++;
                break;
            case ImportAction.Update:
                counts.Updated++;
                break;
            case ImportAction.ChangedHere:
                changedHere.Add(subject);
                break;
            case ImportAction.Conflict:
            case ImportAction.Foreign:
                conflicts.Add(subject);
                break;
            case ImportAction.DeletedHere:
                deletedHere.Add(subject);
                break;
            default:
                counts.Unchanged++;
                break;
        }
    }

    static Node Resolve(ImportPackage package, PackageNode listed, ImportTargetMark mark, HashSet<long> released, Dictionary<long, ImportedNode> known) => new() {
        Id = listed.Id,
        Name = listed.Name,
        ContentType = listed.ContentType,
        Content = package.ReadContent(listed),
        Substance = listed.Substance,
        SkipEmbedding = listed.SkipEmbedding,
        Status = listed.Status,
        Severity = listed.Severity,
        Refinement = listed.Refinement,
        X = listed.X,
        Y = listed.Y,
        OwnerId = Array.Find(mark.Owners, o => o.OldId == listed.OwnerId)?.NewId ?? mark.DefaultOwner,
        Access = listed.Access,
        RootNodeId = listed.RootNodeId is { } root && (released.Contains(root) || known.ContainsKey(root) && !package.LeftOut.Contains(root)) ? root : null,
        Created = listed.Created,
        LastUpdate = listed.LastUpdate
    };
}
