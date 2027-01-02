using Backend.Models.Imports;
using Backend.Models.Nodes;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Info;

namespace Backend.Services.Imports;

/// <summary>
/// brings a released package into this instance
/// </summary>
public class ImportService(IEntityManager database, ImportTargetService target, PackageReader reader, ImportMemory memory, NodeImporter nodeImporter) {
    readonly IEntityManager database = database;
    readonly ImportTargetService target = target;
    readonly PackageReader reader = reader;
    readonly ImportMemory memory = memory;
    readonly NodeImporter nodeImporter = nodeImporter;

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

        Dictionary<long, ImportAction> actions = await CompareNodes(package, mark, known);

        ImportReport report = new() {
            Part = package.Part,
            Nodes = new() { InPackage = package.Nodes.Length },
            Links = new() { InPackage = package.Links.Length },
            NewPart = new() { First = parts.All(p => p.Part != package.Part), KnownParts = parts.Select(p => p.Part).Order().ToArray() }
        };

        if (!check)
            await memory.NoteRelease(package);

        await ImportNodes(package, mark, actions, check, report);
        return report;
    }

    async Task<Dictionary<long, ImportAction>> CompareNodes(ImportPackage package, ImportTargetMark mark, Dictionary<long, ImportedNode> known) {
        HashSet<long> released = package.Nodes.Select(n => n.Id).ToHashSet();
        Dictionary<long, ImportAction> actions = [];
        PackageProblems problems = new();

        foreach (PackageNode listed in package.Nodes) {
            string fingerprint = NodeFingerprint.Of(Resolve(package, listed, mark, released), listed.Type);
            (Node here, string type) = await nodeImporter.Load(listed.Id);
            ImportedNode record = known.GetValueOrDefault(listed.Id);

            if (record == null && here != null)
                problems.Add("number_taken", listed.Id);
            else if (record != null && record.Created.Ticks != listed.Created.Ticks)
                problems.Add("other_source", listed.Id);
            else if (record != null && record.Part != package.Part && record.Fingerprint != fingerprint)
                problems.Add("other_part", listed.Id);

            actions[listed.Id] = ImportDecision.Of(record?.Fingerprint, here == null ? null : NodeFingerprint.Of(here, type), fingerprint);
        }

        problems.Refuse();
        return actions;
    }

    async Task ImportNodes(ImportPackage package, ImportTargetMark mark, Dictionary<long, ImportAction> actions, bool check, ImportReport report) {
        HashSet<long> released = package.Nodes.Select(n => n.Id).ToHashSet();
        Dictionary<(long Old, long New, bool Defaulted), int> owners = [];

        foreach (PackageNode listed in package.Nodes) {
            Node node;
            ImportAction action = actions[listed.Id];
            try {
                node = Resolve(package, listed, mark, released);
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

    static Node Resolve(ImportPackage package, PackageNode listed, ImportTargetMark mark, HashSet<long> released) => new() {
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
        RootNodeId = listed.RootNodeId is { } root && released.Contains(root) ? root : null,
        Created = listed.Created,
        LastUpdate = listed.LastUpdate
    };
}
