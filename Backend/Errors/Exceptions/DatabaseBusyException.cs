namespace Backend.Errors.Exceptions;

/// <summary>
/// a write found no free slot in time and was not started
/// </summary>
public class DatabaseBusyException : Exception {

    /// <summary>
    /// creates a new <see cref="DatabaseBusyException"/>
    /// </summary>
    public DatabaseBusyException()
        : base("The database is busy. The write was not started and can be repeated.") {
    }
}
