namespace Backend.Models.Imports;

/// <summary>
/// whether a part is new to this instance, to show a misspelt part name
/// </summary>
public class NewPart {

    /// <summary>
    /// whether no release of the part was imported before
    /// </summary>
    public bool First { get; set; }

    /// <summary>
    /// names of the parts imported before
    /// </summary>
    public string[] KnownParts { get; set; }
}
