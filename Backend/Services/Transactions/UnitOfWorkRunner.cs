using Backend.Services.NodeChanges;
using Microsoft.Data.Sqlite;
using Npgsql;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Info;

namespace Backend.Services.Transactions;

/// <summary>Runs database work as units of work with retry, observation and change publication.</summary>
public sealed class UnitOfWorkRunner {
    readonly IEntityManager database;
    readonly NodeChangeFeed feed;
    readonly IEnumerable<INodeChangeObserver> observers;

    /// <summary>Creates a new <see cref="UnitOfWorkRunner"/>.</summary>
    /// <param name="database">The application database.</param>
    /// <param name="feed">The committed change publication boundary.</param>
    /// <param name="observers">The registered in-transaction node observers.</param>
    public UnitOfWorkRunner(IEntityManager database, NodeChangeFeed feed, IEnumerable<INodeChangeObserver> observers) {
        this.database = database;
        this.feed = feed;
        this.observers = observers;
    }

    /// <summary>Runs <paramref name="action"/> in one transaction which commits when it returns.</summary>
    /// <typeparam name="T">The result type of the action.</typeparam>
    /// <param name="action">The work to run in the transaction.</param>
    /// <returns>The result of the action.</returns>
    public Task<T> RunAsync<T>(Func<Transaction, Task<T>> action) =>
        ExecuteAsync(work => action(work.Transaction), false, false, default);

    internal Task<T> RunAsync<T>(Func<UnitOfWork, Task<T>> action, bool serializable, CancellationToken ct = default) =>
        ExecuteAsync(action, serializable, true, ct);

    internal Task RunAsync(Func<UnitOfWork, Task> action, bool serializable, CancellationToken ct = default) =>
        ExecuteAsync(async work => {
            await action(work);
            return true;
        }, serializable, true, ct);

    /// <summary>Identifies a unique-key conflict of either database.</summary>
    /// <param name="exception">The observed failure.</param>
    /// <returns>Whether a unique key was violated.</returns>
    public static bool IsUniqueViolation(Exception exception) {
        for (Exception current = exception; current != null; current = current.InnerException)
            if (current is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } ||
                current is SqliteException { SqliteExtendedErrorCode: 2067 or 1555 })
                return true;
        return false;
    }

    internal static bool SerializationFailure(Exception exception) {
        for (Exception current = exception; current != null; current = current.InnerException)
            if (current is PostgresException postgres)
                return postgres.SqlState == PostgresErrorCodes.SerializationFailure;
        return false;
    }

    async Task<T> ExecuteAsync<T>(Func<UnitOfWork, Task<T>> action, bool serializable, bool publish, CancellationToken ct) {
        for (int attempt = 0; ; attempt++) {
            ct.ThrowIfCancellationRequested();
            bool commitConfirmed = false;
            try {
                Transaction transaction = Open(serializable);
                NpgsqlConnection connection = transaction.DbTransaction.Connection as NpgsqlConnection;
                Exception failure = null;
                try {
                    UnitOfWork work = new(database, transaction, observers);
                    T result = await action(work);
                    void Commit() {
                        transaction.Commit();
                        commitConfirmed = true;
                    }
                    if (publish)
                        await feed.CommitAsync(Commit, work.Changes, work.UserId, work.KeyId, ct);
                    else
                        Commit();
                    return result;
                }
                catch (Exception exception) {
                    failure = exception;
                    throw;
                }
                finally {
                    await CloseAsync(transaction, connection, failure != null, publish);
                }
            }
            catch (Exception exception) when (attempt < 7 && !commitConfirmed && SerializationFailure(exception)) {
                await Task.Delay(Random.Shared.Next(10, Math.Min(200, 20 << attempt)), ct);
            }
        }
    }

    Transaction Open(bool serializable) {
        Transaction transaction = database.Transaction();
        try {
            if (serializable && database.DBClient.DBInfo is PostgreInfo)
                database.DBClient.NonQuery(transaction, "SET TRANSACTION ISOLATION LEVEL SERIALIZABLE");
            return transaction;
        }
        catch {
            transaction.Dispose();
            throw;
        }
    }

    async Task CloseAsync(Transaction transaction, NpgsqlConnection connection, bool failed, bool publish) {
        try {
            transaction.Dispose();
        }
        catch (InvalidOperationException) when (connection != null && failed) {
            // Pooshit.Ocelot 0.25.0-preview.1 rolls back completed Npgsql transactions during disposal (#24312).
            transaction.DbTransaction.Dispose();
            connection.Dispose();
        }
        catch when (publish) {
            await feed.ResetAsync();
            throw;
        }
    }
}
