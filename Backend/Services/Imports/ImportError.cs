using Microsoft.Data.Sqlite;
using Npgsql;

namespace Backend.Services.Imports;

/// <summary>
/// describes a failure of an import command without anything the database or the package holds
/// </summary>
public static class ImportError {

    /// <summary>
    /// kind of the error and the error code of the database
    /// </summary>
    /// <param name="exception">the observed failure</param>
    /// <returns>text free of names, values and addresses</returns>
    public static string Describe(Exception exception) {
        for (Exception current = exception; current != null; current = current.InnerException) {
            if (current is PostgresException postgres)
                return $"{exception.GetType().Name} database={postgres.SqlState}";
            if (current is SqliteException sqlite)
                return $"{exception.GetType().Name} database={sqlite.SqliteExtendedErrorCode}";
        }

        return exception.GetType().Name;
    }
}
