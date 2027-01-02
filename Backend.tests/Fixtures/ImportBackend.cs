namespace Backend.tests.Fixtures;

/// <summary>
/// database product an import test runs against
/// </summary>
public enum ImportBackend {
    /// <summary>a SQLite file</summary>
    Sqlite,

    /// <summary>a throwaway database on the server named by POSTGRES_CONNECTION</summary>
    Postgres
}
