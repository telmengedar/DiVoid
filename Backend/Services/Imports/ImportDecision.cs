namespace Backend.Services.Imports;

/// <summary>
/// decides what to do from the fingerprints of memory, database and package
/// </summary>
static class ImportDecision {

    /// <summary>
    /// decides for one node or link
    /// </summary>
    /// <param name="memory">as written last time, null if never written</param>
    /// <param name="here">as it is in the database, null if it is not there</param>
    /// <param name="package">as the package would be written</param>
    /// <returns>what to do</returns>
    internal static ImportAction Of(string memory, string here, string package) {
        if (memory == null) {
            if (here == null)
                return ImportAction.Create;
            return here == package ? ImportAction.Adopt : ImportAction.Foreign;
        }

        if (here == null)
            return ImportAction.DeletedHere;
        if (here == package)
            return memory == package ? ImportAction.Unchanged : ImportAction.Refresh;
        if (here == memory)
            return ImportAction.Update;
        return package == memory ? ImportAction.ChangedHere : ImportAction.Conflict;
    }
}
