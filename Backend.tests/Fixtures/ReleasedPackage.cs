using System.Security.Cryptography;
using System.Text;
using Pooshit.Json;

namespace Backend.tests.Fixtures;

/// <summary>
/// released package of invented nodes, written into a folder of its own
/// </summary>
public sealed class ReleasedPackage : IDisposable {
    readonly TemporaryDirectory directory = new(false);

    /// <summary>
    /// folder of the package
    /// </summary>
    public string Folder => directory.Path;

    /// <summary>
    /// name of the part
    /// </summary>
    public string Part { get; set; } = "orchard";

    /// <summary>
    /// time of the release
    /// </summary>
    public string ReleasedAt { get; set; } = "2030-05-01T08:00:00";

    /// <summary>
    /// ids of the export which were not released
    /// </summary>
    public List<long> LeftOut { get; } = [];

    /// <summary>
    /// time since which the export selected changes, null for a full export
    /// </summary>
    public string? ChangedSince { get; set; }

    /// <summary>
    /// records of the node list
    /// </summary>
    public List<Dictionary<string, object?>> Nodes { get; } = [];

    /// <summary>
    /// records of the link list
    /// </summary>
    public List<Dictionary<string, object?>> Links { get; } = [];

    /// <summary>
    /// records of the border list
    /// </summary>
    public List<Dictionary<string, object?>> Border { get; } = [];

    /// <summary>
    /// contents by node id
    /// </summary>
    public Dictionary<long, byte[]> Contents { get; } = [];

    /// <summary>
    /// changes the release mark before it is written
    /// </summary>
    public Action<Dictionary<string, object?>>? AlterRelease { get; set; }

    /// <summary>
    /// changes the node records after the content fields were filled in
    /// </summary>
    public Action? AlterNodes { get; set; }

    /// <summary>
    /// changes the manifest before it is written
    /// </summary>
    public Action<Dictionary<string, object?>>? AlterManifest { get; set; }

    /// <summary>
    /// changes the text of every list and of the release mark, for values the writer cannot express
    /// </summary>
    public Func<string, string>? AlterText { get; set; }

    /// <summary>
    /// adds a node
    /// </summary>
    /// <param name="id">number of the node</param>
    /// <param name="content">content, null for none</param>
    /// <returns>the record, open for changes</returns>
    public Dictionary<string, object?> Node(long id, string? content = null) {
        Dictionary<string, object?> node = new() {
            ["id"] = id,
            ["type"] = "note",
            ["name"] = $"plum {id}",
            ["status"] = null,
            ["severity"] = null,
            ["refinement"] = null,
            ["substance"] = null,
            ["rootNodeId"] = null,
            ["x"] = 0L,
            ["y"] = 0L,
            ["access"] = "Read, Write",
            ["skipEmbedding"] = false,
            ["ownerId"] = 7L,
            ["organizationId"] = null,
            ["created"] = "2029-01-02T03:04:05.123456",
            ["lastUpdate"] = "2029-02-03T04:05:06.654321",
            ["contentType"] = content == null ? null : "text/markdown; charset=utf-8"
        };
        Nodes.Add(node);
        if (content != null)
            Contents[id] = Encoding.UTF8.GetBytes(content);
        return node;
    }

    /// <summary>
    /// adds a link between two released nodes
    /// </summary>
    /// <returns>the record, open for changes</returns>
    public Dictionary<string, object?> Link(long source, long target, string linkType = "None", string? context = null) {
        Dictionary<string, object?> link = new() { ["sourceId"] = source, ["targetId"] = target, ["linkType"] = linkType, ["context"] = context };
        Links.Add(link);
        return link;
    }

    /// <summary>
    /// adds a link with one end outside of the package
    /// </summary>
    /// <returns>the record, open for changes</returns>
    public Dictionary<string, object?> BorderLink(long source, long target, long inside, string linkType = "None", string? context = null) {
        Dictionary<string, object?> link = new() { ["sourceId"] = source, ["targetId"] = target, ["linkType"] = linkType, ["context"] = context, ["inside"] = inside };
        Border.Add(link);
        return link;
    }

    /// <summary>
    /// checksum of a file of the package
    /// </summary>
    /// <param name="file">path below the folder</param>
    /// <returns>lower case sha-256</returns>
    public string Checksum(string file) => Hash(File.ReadAllBytes(Path.Combine(Folder, file)));

    /// <summary>
    /// writes the package, replacing what was written before
    /// </summary>
    /// <returns>checksum of the release mark</returns>
    public string Write() {
        if (Directory.Exists(Folder))
            Directory.Delete(Folder, true);
        Directory.CreateDirectory(Path.Combine(Folder, "content"));

        foreach (Dictionary<string, object?> node in Nodes) {
            long id = (long)node["id"]!;
            bool present = Contents.TryGetValue(id, out byte[]? content);
            node["contentLength"] = present ? (object)(long)content!.Length : null;
            node["contentSha256"] = present ? Hash(content!) : null;
            node["contentFile"] = present ? $"content/{id}" : null;
            if (present)
                File.WriteAllBytes(Path.Combine(Folder, "content", id.ToString()), content!);
        }

        AlterNodes?.Invoke();
        Lines("nodes.jsonl", Nodes);
        Lines("links.jsonl", Links);
        Lines("border.jsonl", Border);
        Dictionary<string, object?> manifest = new() {
            ["formatVersion"] = 1L,
            ["selection"] = new Dictionary<string, object?> { ["changedSince"] = ChangedSince },
            ["counts"] = new Dictionary<string, object?> {
                ["nodes"] = (long)Nodes.Count,
                ["contents"] = (long)Contents.Count,
                ["links"] = (long)Links.Count,
                ["borderLinks"] = (long)Border.Count
            },
            ["checksums"] = new Dictionary<string, object?> {
                ["nodes.jsonl"] = Checksum("nodes.jsonl"),
                ["links.jsonl"] = Checksum("links.jsonl"),
                ["border.jsonl"] = Checksum("border.jsonl")
            }
        };
        AlterManifest?.Invoke(manifest);
        Document("manifest.json", manifest);

        Dictionary<string, object?> release = new() {
            ["releaseVersion"] = 1L,
            ["part"] = Part,
            ["releasedAt"] = ReleasedAt,
            ["sourceManifestSha256"] = new string('a', 64),
            ["manifestSha256"] = Checksum("manifest.json"),
            ["nodesIn"] = (long)(Nodes.Count + LeftOut.Count),
            ["leftOut"] = LeftOut.ToArray(),
            ["checks"] = new object[] { new Dictionary<string, object?> { ["name"] = "finds", ["expected"] = 0L, ["actual"] = 0L } }
        };
        AlterRelease?.Invoke(release);
        Document("release.json", release);
        return Checksum("release.json");
    }

    void Lines(string file, List<Dictionary<string, object?>> records) =>
        Text(file, string.Concat(records.Select(r => Json.WriteString(r) + "\n")));

    void Document(string file, Dictionary<string, object?> document) => Text(file, Json.WriteString(document));

    void Text(string file, string text) => File.WriteAllText(Path.Combine(Folder, file), AlterText?.Invoke(text) ?? text);

    static string Hash(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    /// <inheritdoc />
    public void Dispose() => directory.Dispose();
}
