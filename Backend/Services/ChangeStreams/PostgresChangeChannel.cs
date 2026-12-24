using System.Text;
using Backend.Models.Messages;
using Npgsql;
using Pooshit.Json;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;

namespace Backend.Services.ChangeStreams;

/// <summary>The PostgreSQL notification channel all processes of one DiVoid schema share.</summary>
internal static class PostgresChangeChannel {
    const int PayloadLimit = 8000;

    /// <summary>Queues the changes for delivery at the commit of <paramref name="transaction"/>.</summary>
    /// <param name="database">The application database.</param>
    /// <param name="transaction">The transaction making the changes.</param>
    /// <param name="changes">The recorded changes.</param>
    /// <returns>The asynchronous operation.</returns>
    internal static Task NotifyAsync(IEntityManager database, Transaction transaction, IEnumerable<ChangeRecord> changes) =>
        database.DBClient.NonQueryAsync(transaction, "SELECT pg_notify('divoid_changes_v1_' || to_regclass(@1)::oid::text, payload) FROM unnest(@2) AS payload",
            Table(database), changes.Select(Write).ToArray());

    /// <summary>Opens the dedicated session which receives the changes of every process.</summary>
    /// <param name="database">The application database.</param>
    /// <param name="receive">Receives each delivered change, or null when a change could not be described.</param>
    /// <param name="cancellationToken">The listener lifetime.</param>
    /// <returns>The listening connection.</returns>
    internal static async Task<NpgsqlConnection> ListenAsync(IEntityManager database, Action<ChangeRecord> receive, CancellationToken cancellationToken) {
        NpgsqlConnection connection = await OpenAsync(database, cancellationToken);
        try {
            connection.Notification += (_, notification) => receive(Read(notification.Payload));
            await using NpgsqlCommand resolve = new("SELECT 'divoid_changes_v1_' || to_regclass(@table)::oid::text", connection);
            resolve.Parameters.AddWithValue("table", Table(database));
            if (await resolve.ExecuteScalarAsync(cancellationToken) is not string channel)
                throw new InvalidOperationException("The change notification schema is unavailable.");
            await using NpgsqlCommand listen = new("LISTEN " + channel, connection);
            await listen.ExecuteNonQueryAsync(cancellationToken);
            return connection;
        } catch {
            await connection.DisposeAsync();
            throw;
        }
    }

    static async Task<NpgsqlConnection> OpenAsync(IEntityManager database, CancellationToken cancellationToken) {
        using IConnection borrowed = await database.DBClient.Connection.ConnectAsync();
        NpgsqlConnection original = (NpgsqlConnection)borrowed.Connection;
        NpgsqlConnectionStringBuilder settings = new(original.ConnectionString) {
            Pooling = false, Multiplexing = false, Enlist = false, KeepAlive = 0, Timeout = 15, CommandTimeout = 15,
            TcpKeepAlive = true, TcpKeepAliveTime = 30, TcpKeepAliveInterval = 10, ApplicationName = "divoid-change-listener"
        };
        NpgsqlConnection connection = original.CloneWith(settings.ConnectionString);
        try {
            await connection.OpenAsync(cancellationToken);
            return connection;
        } catch {
            await connection.DisposeAsync();
            throw;
        }
    }

    static string Table(IEntityManager database) => database.DBClient.DBInfo.MaskColumn(database.Model<Message>().Descriptor.TableName);

    static string Write(ChangeRecord change) {
        string payload = Json.WriteString(change);
        return Encoding.UTF8.GetByteCount(payload) < PayloadLimit ? payload : "";
    }

    static ChangeRecord Read(string payload) {
        try {
            return Json.Read<ChangeRecord>(payload);
        } catch (Exception) {
            return null;
        }
    }
}
