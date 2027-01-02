namespace Backend.Models.Imports;

/// <summary>
/// numbers of an import for nodes or for links
/// </summary>
public class ImportCounts {

    /// <summary>
    /// number the package lists
    /// </summary>
    public int InPackage { get; set; }

    /// <summary>
    /// number created
    /// </summary>
    public int Created { get; set; }

    /// <summary>
    /// number updated
    /// </summary>
    public int Updated { get; set; }

    /// <summary>
    /// number which already equal the package
    /// </summary>
    public int Unchanged { get; set; }
}
