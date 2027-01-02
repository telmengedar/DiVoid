using System.Security.Cryptography;

namespace Backend.Models.Imports;

/// <summary>
/// released package which passed every check of its files
/// </summary>
public class ImportPackage {

    /// <summary>
    /// folder the package was read from
    /// </summary>
    public string Folder { get; set; }

    /// <summary>
    /// name of the part which moves
    /// </summary>
    public string Part { get; set; }

    /// <summary>
    /// time of the release in UTC
    /// </summary>
    public DateTime ReleasedAt { get; set; }

    /// <summary>
    /// checksum of the release mark
    /// </summary>
    public string Release { get; set; }

    /// <summary>
    /// nodes of the export which were not released
    /// </summary>
    public HashSet<long> LeftOut { get; set; }

    /// <summary>
    /// whether the export only selected what changed since a time
    /// </summary>
    public bool Partial { get; set; }

    /// <summary>
    /// released nodes, ordered by number
    /// </summary>
    public PackageNode[] Nodes { get; set; }

    /// <summary>
    /// links with both ends in the package
    /// </summary>
    public PackageLink[] Links { get; set; }

    /// <summary>
    /// links with one end in the package
    /// </summary>
    public PackageLink[] BorderLinks { get; set; }

    /// <summary>
    /// reads the content of a node and compares it with its checksum again
    /// </summary>
    /// <param name="node">node of this package</param>
    /// <returns>the bytes, null for a node without content</returns>
    /// <exception cref="ArgumentException">the file changed since the package was checked</exception>
    public byte[] ReadContent(PackageNode node) {
        if (node.ContentSha256 == null)
            return null;

        byte[] content = File.ReadAllBytes(Path.Combine(Folder, "content", node.Id.ToString()));
        if (Convert.ToHexStringLower(SHA256.HashData(content)) != node.ContentSha256)
            throw new ArgumentException($"content_checksum: content of node {node.Id}");
        return content;
    }
}
