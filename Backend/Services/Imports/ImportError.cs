using Microsoft.Data.Sqlite;
using Npgsql;

namespace Backend.Services.Imports;

/// <summary>
/// describes a failure of an import command without anything the database or the package holds
/// </summary>
public static class ImportError {

    /// <summary>
    /// key of <see cref="Exception.Data"/> naming the node or link which was being written
    /// </summary>
    public const string Subject = "import.subject";

    /// <summary>
    /// kind of the error, the node or link being written and the error code of the database
    /// </summary>
    /// <param name="exception">the observed failure</param>
    /// <returns>text free of names, values and addresses</returns>
    public static string Describe(Exception exception) {
        string kind = exception.Data[Subject] is string subject ? $"{exception.GetType().Name} {subject}" : exception.GetType().Name;
        for (Exception current = exception; current != null; current = current.InnerException) {
            if (current is PostgresException postgres)
                return $"{kind} database={postgres.SqlState}";
            if (current is SqliteException sqlite)
                return $"{kind} database={sqlite.SqliteExtendedErrorCode}";
        }

        return kind;
    }
}
