using Backend.Models.Nodes;

namespace Backend.Models.Imports;

/// <summary>
/// node as a package lists it
/// </summary>
public class PackageNode {

    /// <summary>
    /// number of the node
    /// </summary>
    public long Id { get; set; }

    /// <summary>
    /// type name, null for a node without type
    /// </summary>
    public string Type { get; set; }

    /// <summary>
    /// owner in the source
    /// </summary>
    public long OwnerId { get; set; }

    /// <summary>
    /// root in the source
    /// </summary>
    public long? RootNodeId { get; set; }

    /// <summary>
    /// organization in the source
    /// </summary>
    public long? OrganizationId { get; set; }

    /// <summary>
    /// name of the node
    /// </summary>
    public string Name { get; set; }

    /// <summary>
    /// lifecycle status
    /// </summary>
    public string Status { get; set; }

    /// <summary>
    /// priority signal
    /// </summary>
    public int? Severity { get; set; }

    /// <summary>
    /// maturity signal
    /// </summary>
    public string Refinement { get; set; }

    /// <summary>
    /// condensed form of the content
    /// </summary>
    public string Substance { get; set; }

    /// <summary>
    /// canvas position, horizontal
    /// </summary>
    public double X { get; set; }

    /// <summary>
    /// canvas position, vertical
    /// </summary>
    public double Y { get; set; }

    /// <summary>
    /// access flags
    /// </summary>
    public NodeAccess Access { get; set; }

    /// <summary>
    /// whether the node is excluded from semantic search
    /// </summary>
    public bool SkipEmbedding { get; set; }

    /// <summary>
    /// creation time in UTC
    /// </summary>
    public DateTime Created { get; set; }

    /// <summary>
    /// time of the last change in UTC
    /// </summary>
    public DateTime LastUpdate { get; set; }

    /// <summary>
    /// content type
    /// </summary>
    public string ContentType { get; set; }

    /// <summary>
    /// number of bytes of the content, null for a node without content
    /// </summary>
    public long? ContentLength { get; set; }

    /// <summary>
    /// checksum of the content, null for a node without content
    /// </summary>
    public string ContentSha256 { get; set; }
}
