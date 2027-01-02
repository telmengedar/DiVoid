namespace Backend.Models.Imports;

/// <summary>
/// owner of imported nodes in this instance for an owner of the package
/// </summary>
public class OwnerMapping {

    /// <summary>
    /// owner id as the package names it
    /// </summary>
    public long OldId { get; set; }

    /// <summary>
    /// id of the user of this instance
    /// </summary>
    public long NewId { get; set; }
}
