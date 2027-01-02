namespace Backend.Models.Imports;

/// <summary>
/// mark of a database which accepts imports
/// </summary>
public class ImportTargetMark {

    /// <summary>
    /// id of the first node created in this instance; imported nodes are below it
    /// </summary>
    public long FirstNewId { get; set; }

    /// <summary>
    /// owner of imported nodes whose owner has no mapping
    /// </summary>
    public long DefaultOwner { get; set; }

    /// <summary>
    /// owners which have a user of their own
    /// </summary>
    public OwnerMapping[] Owners { get; set; }
}
