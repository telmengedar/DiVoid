using Backend.Models.Nodes;
using Pooshit.Ocelot.Entities.Attributes;

namespace Backend.Models.Imports;

/// <summary>
/// what the importer wrote for the link of a pair of nodes
/// </summary>
public class ImportedLink {

    /// <summary>
    /// number of the source node
    /// </summary>
    [Index("source")]
    public long SourceId { get; set; }

    /// <summary>
    /// number of the target node
    /// </summary>
    [Index("target")]
    public long TargetId { get; set; }

    /// <summary>
    /// direction as written
    /// </summary>
    [DefaultValue((int)LinkType.None)]
    public LinkType LinkType { get; set; }

    /// <summary>
    /// label as written
    /// </summary>
    public string Context { get; set; }

    /// <summary>
    /// release time of the newest release which brought this value, as ticks in UTC
    /// </summary>
    [DefaultValue(0)]
    public long ReleasedAt { get; set; }
}
