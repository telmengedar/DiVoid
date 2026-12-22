using Backend.Models.Messages;
using Microsoft.Data.Sqlite;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Info;
using Pooshit.Ocelot.Schemas;

namespace Backend.tests.Fixtures;

/// <summary>An isolated SQLite file database with the message table, unrelated to any graph-feed fixture.</summary>
public sealed class ForeignSqliteDatabase : IDisposable {
    readonly string connectionString;
    readonly string sqlitePath;

    ForeignSqliteDatabase(string connectionString, string sqlitePath) {
        this.connectionString = connectionString;
        this.sqlitePath = sqlitePath;
    }

    /// <summary>Creates the database file and its message table.</summary>
    /// <param name="observeConnection">Observer for every SQLite connection the database creates.</param>
    /// <returns>The initialized database.</returns>
    public static async Task<ForeignSqliteDatabase> CreateAsync(Action<SqliteConnection> observeConnection) {
        string sqlitePath = Path.Combine(Path.GetTempPath(), "foreign-messages-" + Guid.NewGuid().ToString("N") + ".db3");
        string connectionString = new SqliteConnectionStringBuilder { DataSource = sqlitePath }.ConnectionString;
        IEntityManager entities = new EntityManager(ClientFactory.Create(() => {
            SqliteConnection connection = new(connectionString);
            observeConnection(connection);
            return connection;
        }, new SQLiteInfo(), false, true));
        ForeignSqliteDatabase database = new(connectionString, sqlitePath);
        try {
            using Transaction migration = entities.Transaction();
            await new SchemaService(entities.DBClient).CreateOrUpdateSchema<Message>(migration);
            migration.Commit();
            return database;
        } catch {
            database.Dispose();
            throw;
        }
    }

    /// <inheritdoc />
    public void Dispose() {
        using SqliteConnection pool = new(connectionString);
        SqliteConnection.ClearPool(pool);
        try {
            File.Delete(sqlitePath);
        } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
        }
    }
}
