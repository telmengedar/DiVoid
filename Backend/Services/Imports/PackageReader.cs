using System.Security.Cryptography;
using System.Text;
using Backend.Models.Imports;
using Backend.Models.Nodes;

namespace Backend.Services.Imports;

/// <summary>
/// reads a released package and checks its files completely
/// </summary>
public class PackageReader {
    const string ReleaseFile = "release.json";
    const string ManifestFile = "manifest.json";
    const string NodesFile = "nodes.jsonl";
    const string LinksFile = "links.jsonl";
    const string BorderFile = "border.jsonl";
    const string ContentFolder = "content";

    static readonly string[] NodeFields = [
        "id", "type", "name", "status", "severity", "refinement", "substance", "rootNodeId", "x", "y", "access", "skipEmbedding",
        "ownerId", "organizationId", "created", "lastUpdate", "contentType", "contentLength", "contentSha256", "contentFile"
    ];

    static readonly string[] LinkFields = ["sourceId", "targetId", "linkType", "context"];

    static readonly UTF8Encoding Utf8 = new(false, true);

    /// <summary>
    /// reads and checks a package
    /// </summary>
    /// <param name="folder">folder of the package</param>
    /// <param name="release">checksum of the release mark as the caller names it</param>
    /// <param name="firstNewId">first id of nodes created in this instance</param>
    /// <param name="postgres">whether the package is to be stored in PostgreSQL</param>
    /// <returns>the checked package</returns>
    /// <exception cref="ArgumentException">any check failed</exception>
    public ImportPackage Read(string folder, string release, long firstNewId, bool postgres) {
        RequireFolder(folder);

        byte[] markBytes = File.ReadAllBytes(Path.Combine(folder, ReleaseFile));
        string markChecksum = Checksum(markBytes);
        if (!string.Equals(markChecksum, release, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"release_checksum: {ReleaseFile} does not have the checksum given in the call");

        byte[] manifestBytes = File.ReadAllBytes(Path.Combine(folder, ManifestFile));
        ImportPackage package = new() { Folder = folder, Release = markChecksum };
        StrictRecord manifest = ReadDocument(ManifestFile, manifestBytes);
        StrictRecord mark = ReadDocument(ReleaseFile, markBytes);

        long nodesIn = 0;
        InFile(ReleaseFile, () => nodesIn = ReadMark(mark, Checksum(manifestBytes), package));

        Dictionary<string, object> expected = [];
        InFile(ManifestFile, () => {
            if (manifest.Number("formatVersion") != 1)
                throw new ArgumentException("unknown format version");
            package.Partial = !manifest.Object("selection").IsNull("changedSince");
            StrictRecord counts = manifest.Object("counts");
            StrictRecord checksums = manifest.Object("checksums");
            foreach (string count in new[] { "nodes", "contents", "links", "borderLinks" })
                expected[count] = counts.Number(count);
            foreach (string file in new[] { NodesFile, LinksFile, BorderFile })
                expected[file] = checksums.Text(file);
        });

        PackageProblems problems = new();
        package.Nodes = ReadLines(folder, NodesFile, expected, record => ReadNode(record.Exactly(NodeFields)));
        package.Links = ReadLines(folder, LinksFile, expected, record => ReadLink(record.Exactly(LinkFields)));
        (PackageLink Link, long Inside)[] border = ReadLines(folder, BorderFile, expected,
            record => (ReadLink(record.Exactly([.. LinkFields, "inside"])), record.Number("inside")));
        package.BorderLinks = border.Select(b => b.Link).ToArray();

        CheckNodes(package, firstNewId, postgres, problems);
        CheckContents(package, problems);
        CheckLinks(package, border, postgres, problems);
        CheckCounts(package, expected, nodesIn, problems);
        problems.Refuse();

        package.Nodes = package.Nodes.OrderBy(n => n.Id).ToArray();
        return package;
    }

    static void RequireFolder(string folder) {
        DirectoryInfo root = new(folder);
        if (!root.Exists || root.LinkTarget != null)
            throw new ArgumentException("package_folder: the package folder does not exist or is a link");

        FileSystemInfo[] entries = root.GetFileSystemInfos();
        string[] files = [BorderFile, LinksFile, ManifestFile, NodesFile, ReleaseFile];
        bool exact = entries.Length == files.Length + 1
                     && files.All(f => entries.Any(e => e is FileInfo && e.Name == f))
                     && entries.Any(e => e is DirectoryInfo && e.Name == ContentFolder);
        if (!exact)
            throw new ArgumentException($"package_files: the folder has to hold exactly {string.Join(", ", files)} and {ContentFolder}/");

        FileSystemInfo[] contents = new DirectoryInfo(Path.Combine(folder, ContentFolder)).GetFileSystemInfos();
        if (entries.Concat(contents).Any(e => e.LinkTarget != null) || contents.Any(e => e is not FileInfo))
            throw new ArgumentException("package_files: the package must hold neither links nor further folders");
    }

    static StrictRecord ReadDocument(string file, byte[] bytes) {
        StrictRecord record = null;
        InFile(file, () => record = StrictRecord.Read(Utf8.GetString(bytes)));
        return record;
    }

    static void InFile(string file, Action read) {
        try {
            read();
        } catch (ArgumentException ex) {
            throw new ArgumentException($"bad_record: {file}: {ex.Message}");
        }
    }

    static long ReadMark(StrictRecord mark, string manifestChecksum, ImportPackage package) {
        mark.Exactly("releaseVersion", "part", "releasedAt", "sourceManifestSha256", "manifestSha256", "nodesIn", "leftOut", "checks");
        if (mark.Number("releaseVersion") != 1)
            throw new ArgumentException("unknown release version");

        package.Part = mark.Text("part");
        if (string.IsNullOrWhiteSpace(package.Part))
            throw new ArgumentException("the part has no name");
        package.ReleasedAt = mark.Time("releasedAt");

        string source = mark.Text("sourceManifestSha256");
        if (source.Length != 64 || !source.All(char.IsAsciiHexDigit))
            throw new ArgumentException("sourceManifestSha256 is no checksum");
        if (!string.Equals(mark.Text("manifestSha256"), manifestChecksum, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"{ManifestFile} does not have the checksum in manifestSha256");

        object[] leftOut = mark.Items("leftOut");
        package.LeftOut = leftOut.Select(id => id as long? ?? throw new ArgumentException("leftOut holds something else than ids")).ToHashSet();
        if (package.LeftOut.Count != leftOut.Length)
            throw new ArgumentException("leftOut names an id twice");

        object[] checks = mark.Items("checks");
        if (checks.Length == 0)
            throw new ArgumentException("there are no checks");
        foreach (StrictRecord check in checks.Select(StrictRecord.Of)) {
            check.Exactly("name", "expected", "actual");
            check.Text("name");
            if (check.Number("expected") != check.Number("actual"))
                throw new ArgumentException("a check is not equal");
        }

        return mark.Number("nodesIn");
    }

    static T[] ReadLines<T>(string folder, string file, Dictionary<string, object> expected, Func<StrictRecord, T> read) {
        byte[] bytes = File.ReadAllBytes(Path.Combine(folder, file));
        if (!string.Equals((string)expected[file], Checksum(bytes), StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"list_checksum: {file} does not have the checksum of the manifest");

        List<T> records = [];
        InFile(file, () => {
            string[] lines = Utf8.GetString(bytes).Split('\n');
            if (lines[^1].Length != 0)
                throw new ArgumentException("the last line has no end");

            for (int i = 0; i < lines.Length - 1; i++) {
                try {
                    records.Add(read(StrictRecord.Read(lines[i])));
                } catch (ArgumentException ex) {
                    throw new ArgumentException($"line {i + 1}: {ex.Message}");
                }
            }
        });
        return records.ToArray();
    }

    static PackageNode ReadNode(StrictRecord record) {
        PackageNode node = new() {
            Id = record.Number("id"),
            Type = record.TextOrNull("type"),
            Name = record.TextOrNull("name"),
            Status = record.TextOrNull("status"),
            Severity = record.NumberOrNull("severity") is { } severity
                ? severity is >= int.MinValue and <= int.MaxValue ? (int)severity : throw new ArgumentException("field 'severity' is too large")
                : null,
            Refinement = record.TextOrNull("refinement"),
            Substance = record.TextOrNull("substance"),
            RootNodeId = record.NumberOrNull("rootNodeId"),
            X = record.Decimal("x"),
            Y = record.Decimal("y"),
            Access = Known<NodeAccess>(record, "access", Enumerable.Range(0, 16).Select(v => (NodeAccess)v)),
            SkipEmbedding = record.Flag("skipEmbedding"),
            OwnerId = record.Number("ownerId"),
            OrganizationId = record.NumberOrNull("organizationId"),
            Created = record.Time("created"),
            LastUpdate = record.Time("lastUpdate"),
            ContentType = record.TextOrNull("contentType"),
            ContentSha256 = record.TextOrNull("contentSha256")
        };

        node.ContentLength = record.NumberOrNull("contentLength");
        string file = record.TextOrNull("contentFile");
        bool none = node.ContentSha256 == null && node.ContentLength == null && file == null;
        bool complete = node.ContentSha256 != null && node.ContentLength != null && file == $"{ContentFolder}/{node.Id}";
        if (!none && !complete)
            throw new ArgumentException("contentLength, contentSha256 and contentFile do not fit together");
        return node;
    }

    static PackageLink ReadLink(StrictRecord record) => new(record.Number("sourceId"), record.Number("targetId"),
        Known<LinkType>(record, "linkType", Enum.GetValues<LinkType>()), record.TextOrNull("context"));

    static T Known<T>(StrictRecord record, string field, IEnumerable<T> values) where T : struct, Enum {
        string text = record.Text(field);
        foreach (T value in values) {
            if (value.ToString() == text)
                return value;
        }

        throw new ArgumentException($"field '{field}' has an unknown value");
    }

    static void CheckNodes(ImportPackage package, long firstNewId, bool postgres, PackageProblems problems) {
        HashSet<long> ids = [];
        if (postgres && HasNul(package.Part))
            problems.Add("nul_character", "the part name");
        if (HasHalfSurrogate(package.Part))
            problems.Add("half_surrogate", "the part name");
        foreach (PackageNode node in package.Nodes) {
            if (node.Id < 1 || node.Id >= firstNewId)
                problems.Add("id_range", node.Id);
            if (!ids.Add(node.Id))
                problems.Add("id_twice", node.Id);
            if (package.LeftOut.Contains(node.Id))
                problems.Add("released_and_left_out", node.Id);
            if (node.Type != null && string.IsNullOrWhiteSpace(node.Type))
                problems.Add("empty_type", node.Id);
            if (IsOddPosition(node.X, postgres) || IsOddPosition(node.Y, postgres))
                problems.Add("position", node.Id);
            string[] texts = [node.Type, node.Name, node.Status, node.Refinement, node.Substance, node.ContentType];
            if (texts.Any(HasHalfSurrogate))
                problems.Add("half_surrogate", node.Id);
            if (!postgres)
                continue;
            if (node.Created.Ticks % TimeSpan.TicksPerMicrosecond != 0 || node.LastUpdate.Ticks % TimeSpan.TicksPerMicrosecond != 0)
                problems.Add("time_precision", node.Id);
            if (texts.Any(HasNul))
                problems.Add("nul_character", node.Id);
        }
    }

    static bool HasNul(string text) => text?.Contains('\0') ?? false;

    static bool HasHalfSurrogate(string text) => text != null && text.Where((c, i) => char.IsHighSurrogate(c)
        ? i + 1 == text.Length || !char.IsLowSurrogate(text[i + 1])
        : char.IsLowSurrogate(c) && (i == 0 || !char.IsHighSurrogate(text[i - 1]))).Any();

    static bool IsOddPosition(double value, bool postgres) => !double.IsFinite(value) || !postgres && value == 0 && double.IsNegative(value);

    static void CheckContents(ImportPackage package, PackageProblems problems) {
        HashSet<string> expected = package.Nodes.Where(n => n.ContentSha256 != null).Select(n => n.Id.ToString()).ToHashSet();
        foreach (string file in Directory.GetFiles(Path.Combine(package.Folder, ContentFolder)).Select(Path.GetFileName)) {
            if (!expected.Contains(file))
                problems.Add("content_without_node", long.TryParse(file, out long id) ? id : "a file not named by an id");
        }

        foreach (PackageNode node in package.Nodes.Where(n => n.ContentSha256 != null)) {
            string path = Path.Combine(package.Folder, ContentFolder, node.Id.ToString());
            if (!File.Exists(path)) {
                problems.Add("content_missing", node.Id);
                continue;
            }

            byte[] content = File.ReadAllBytes(path);
            if (content.LongLength != node.ContentLength)
                problems.Add("content_length", node.Id);
            if (Checksum(content) != node.ContentSha256)
                problems.Add("content_checksum", node.Id);
        }
    }

    static void CheckLinks(ImportPackage package, (PackageLink Link, long Inside)[] border, bool postgres, PackageProblems problems) {
        HashSet<long> ids = package.Nodes.Select(n => n.Id).ToHashSet();
        HashSet<(long, long)> pairs = [];

        void Check(PackageLink link) {
            string pair = $"{link.SourceId}-{link.TargetId}";
            if (link.SourceId == link.TargetId)
                problems.Add("link_to_itself", pair);
            if (!pairs.Add((Math.Min(link.SourceId, link.TargetId), Math.Max(link.SourceId, link.TargetId))))
                problems.Add("link_twice", pair);
            if (postgres && HasNul(link.Context))
                problems.Add("nul_character", pair);
            if (HasHalfSurrogate(link.Context))
                problems.Add("half_surrogate", pair);
        }

        foreach (PackageLink link in package.Links) {
            Check(link);
            if (!ids.Contains(link.SourceId) || !ids.Contains(link.TargetId))
                problems.Add("link_end_missing", $"{link.SourceId}-{link.TargetId}");
        }

        foreach ((PackageLink link, long inside) in border) {
            Check(link);
            bool source = ids.Contains(link.SourceId);
            if (source == ids.Contains(link.TargetId) || inside != (source ? link.SourceId : link.TargetId))
                problems.Add("border_link_ends", $"{link.SourceId}-{link.TargetId}");
        }
    }

    static void CheckCounts(ImportPackage package, Dictionary<string, object> expected, long nodesIn, PackageProblems problems) {
        (string Name, long Actual)[] counts = [
            ("nodes", package.Nodes.Length),
            ("contents", package.Nodes.Count(n => n.ContentSha256 != null)),
            ("links", package.Links.Length),
            ("borderLinks", package.BorderLinks.Length)
        ];
        foreach ((string name, long actual) in counts) {
            if ((long)expected[name] != actual)
                problems.Add("count_differs", name);
        }

        if (nodesIn != package.Nodes.Length + package.LeftOut.Count)
            problems.Add("count_differs", "nodesIn");
    }

    static string Checksum(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));
}
