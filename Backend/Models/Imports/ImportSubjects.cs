namespace Backend.Models.Imports;

/// <summary>
/// nodes and links a finding of an import applies to
/// </summary>
public class ImportSubjects {

    /// <summary>
    /// numbers of the nodes
    /// </summary>
    public List<long> Nodes { get; set; } = [];

    /// <summary>
    /// ends of the links
    /// </summary>
    public List<ImportPair> Links { get; set; } = [];
}
