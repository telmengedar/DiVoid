using Pooshit.Ocelot.Entities.Attributes;

namespace Backend.Models.Imports;

/// <summary>
/// what the importer wrote for a node
/// </summary>
public class ImportedNode {

    /// <summary>
    /// number of the node
    /// </summary>
    [PrimaryKey]
    public long NodeId { get; set; }

    /// <summary>
    /// part the node came with
    /// </summary>
    public string Part { get; set; }

    /// <summary>
    /// creation time of the node in the source
    /// </summary>
    [DefaultValue("0001-01-01 00:00:00")]
    public DateTime Created { get; set; }

    /// <summary>
    /// fingerprint of the node as written
    /// </summary>
    public string Fingerprint { get; set; }
}
