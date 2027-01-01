namespace Backend.Errors.Exceptions;

/// <summary>
/// a write was not carried out because of other writes and can be repeated
/// </summary>
public class DatabaseBusyException : Exception {

    /// <summary>
    /// creates a new <see cref="DatabaseBusyException"/> for a write which found no free slot
    /// </summary>
    public DatabaseBusyException()
        : base("The database is busy. The write was not started and can be repeated.") {
    }

    /// <summary>
    /// creates a new <see cref="DatabaseBusyException"/> for a write the database aborted because of other writes
    /// </summary>
    /// <param name="cause">the failure of the database</param>
    public DatabaseBusyException(Exception cause)
        : base("Other writes touched the same data. Nothing was written and the request can be repeated.", cause) {
    }
}
