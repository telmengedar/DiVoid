namespace Backend.Models.Imports;

/// <summary>
/// owner the nodes of one source owner got
/// </summary>
public class OwnerUse {

    /// <summary>
    /// owner in the source
    /// </summary>
    public long OldId { get; set; }

    /// <summary>
    /// owner in this instance
    /// </summary>
    public long NewId { get; set; }

    /// <summary>
    /// number of nodes
    /// </summary>
    public int Nodes { get; set; }

    /// <summary>
    /// whether the default owner was taken for lack of a mapping
    /// </summary>
    public bool Defaulted { get; set; }
}
