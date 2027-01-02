namespace Backend.Services.Imports;

/// <summary>
/// what an import does with one node or link
/// </summary>
public enum ImportAction {
    /// <summary>not there and never written</summary>
    Create,

    /// <summary>there without the importer having written it, equal to the package</summary>
    Adopt,

    /// <summary>there without the importer having written it, different from the package</summary>
    Foreign,

    /// <summary>written once and deleted in this instance</summary>
    DeletedHere,

    /// <summary>here, memory and package agree</summary>
    Unchanged,

    /// <summary>here equals the package and only the memory is behind</summary>
    Refresh,

    /// <summary>only the package changed</summary>
    Update,

    /// <summary>only this instance changed</summary>
    ChangedHere,

    /// <summary>both changed</summary>
    Conflict,

    /// <summary>kept because a newer release brought another value</summary>
    Older
}
