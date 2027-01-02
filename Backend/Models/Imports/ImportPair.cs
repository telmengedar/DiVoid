namespace Backend.Models.Imports;

/// <summary>
/// pair of nodes a finding about a link applies to
/// </summary>
public class ImportPair {

    /// <summary>
    /// number of the source node
    /// </summary>
    public long SourceId { get; set; }

    /// <summary>
    /// number of the target node
    /// </summary>
    public long TargetId { get; set; }
}
