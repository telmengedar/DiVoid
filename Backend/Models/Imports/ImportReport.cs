namespace Backend.Models.Imports;

/// <summary>
/// outcome of an import in ids, numbers and the part name
/// </summary>
public class ImportReport {

    /// <summary>
    /// name of the part which moves
    /// </summary>
    public string Part { get; set; }

    /// <summary>
    /// numbers of the nodes
    /// </summary>
    public ImportCounts Nodes { get; set; } = new();

    /// <summary>
    /// numbers of the links; those in the package are the ones with both ends in it
    /// </summary>
    public ImportCounts Links { get; set; } = new();
}
