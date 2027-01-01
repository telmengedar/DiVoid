using Backend.Errors.Exceptions;
using Backend.Services.ChangeStreams;
using Backend.Services.NodeChanges;
using Microsoft.Data.Sqlite;
using Npgsql;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Info;

namespace Backend.Services.Transactions;

/// <summary>Runs database work as units of work with a concurrency limit, retry, observation and change publication.</summary>
public sealed class UnitOfWorkRunner {
    /// <summary>The number of units of work one runner executes at once.</summary>
    public const int ConcurrentUnits = 16;

    static readonly TimeSpan SlotWait = TimeSpan.FromSeconds(15);

    readonly SemaphoreSlim slots = new(ConcurrentUnits);
    readonly IEntityManager database;
    readonly ChangeHub hub;
    readonly IEnumerable<INodeChangeObserver> observers;

    /// <summary>Creates a new <see cref="UnitOfWorkRunner"/>.</summary>
    /// <param name="database">The application database.</param>
    /// <param name="hub">The hub serving the change streams of this process.</param>
    /// <param name="observers">The registered in-transaction node observers.</param>
    public UnitOfWorkRunner(IEntityManager database, ChangeHub hub, IEnumerable<INodeChangeObserver> observers) {
        this.database = database;
        this.hub = hub;
        this.observers = observers;
    }

    /// <summary>Runs <paramref name="action"/> in one transaction which commits when it returns.</summary>
    /// <typeparam name="T">The result type of the action.</typeparam>
    /// <param name="action">The work to run in the transaction.</param>
    /// <returns>The result of the action.</returns>
    public Task<T> RunAsync<T>(Func<Transaction, Task<T>> action) =>
        ExecuteAsync(work => action(work.Transaction), false, default);

    /// <summary>Runs <paramref name="action"/> as one unit of work whose recorded changes are published when it commits.</summary>
    /// <typeparam name="T">The result type of the action.</typeparam>
    /// <param name="action">The work to run in the transaction.</param>
    /// <param name="serializable">Whether PostgreSQL runs the transaction with serializable isolation; a request runs at most one such unit.</param>
    /// <param name="ct">The cancellation of the work.</param>
    /// <returns>The result of the action.</returns>
    /// <exception cref="CallerGoneException">the caller was gone before the work was committed</exception>
    /// <exception cref="DatabaseBusyException">no slot became free, or PostgreSQL aborted a serializable unit because of other writes</exception>
    public Task<T> RunAsync<T>(Func<UnitOfWork, Task<T>> action, bool serializable, CancellationToken ct = default) =>
        ExecuteAsync(action, serializable, ct);

    internal Task RunAsync(Func<UnitOfWork, Task> action, bool serializable, CancellationToken ct = default) =>
        ExecuteAsync(async work => {
            await action(work);
            return true;
        }, serializable, ct);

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

    internal static bool SerializationFailure(Exception exception) =>
        SqlState(exception) == PostgresErrorCodes.SerializationFailure;

    static bool ConflictAbort(Exception exception) =>
        SqlState(exception) is PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.OutOfMemory or PostgresErrorCodes.DeadlockDetected;

    static string SqlState(Exception exception) {
        for (Exception current = exception; current != null; current = current.InnerException)
            if (current is PostgresException postgres)
                return postgres.SqlState;
        return null;
    }

    async Task<T> ExecuteAsync<T>(Func<UnitOfWork, Task<T>> action, bool serializable, CancellationToken ct) {
        await EnterAsync(ct);
        try {
            return await AttemptAsync(action, serializable, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) {
            throw new CallerGoneException(ct);
        }
        finally {
            slots.Release();
        }
    }

    async Task EnterAsync(CancellationToken ct) {
        bool entered;
        try {
            entered = await slots.WaitAsync(SlotWait, ct);
        }
        catch (OperationCanceledException) {
            throw new CallerGoneException(ct);
        }

        if (!entered)
            throw new DatabaseBusyException();
    }

    async Task<T> AttemptAsync<T>(Func<UnitOfWork, Task<T>> action, bool serializable, CancellationToken ct) {
        for (int attempt = 0; ; attempt++) {
            ct.ThrowIfCancellationRequested();
            bool commitConfirmed = false;
            try {
                Transaction transaction = await OpenAsync(serializable);
                NpgsqlConnection connection = transaction.DbTransaction.Connection as NpgsqlConnection;
                Exception failure = null;
                try {
                    UnitOfWork work = new(database, transaction, observers);
                    T result = await action(work);
                    ct.ThrowIfCancellationRequested();
                    await CommitAsync(transaction, work.Changes);
                    commitConfirmed = true;
                    return result;
                }
                catch (Exception exception) {
                    failure = exception;
                    throw;
                }
                finally {
                    Close(transaction, connection, failure != null);
                }
            }
            catch (Exception exception) when (attempt < 7 && !commitConfirmed && SerializationFailure(exception)) {
                await Task.Delay(Random.Shared.Next(10, Math.Min(200, 20 << attempt)), ct);
            }
            catch (Exception exception) when (serializable && !commitConfirmed && ConflictAbort(exception)) {
                throw new DatabaseBusyException(exception);
            }
        }
    }

    async Task<Transaction> OpenAsync(bool serializable) {
        Transaction transaction = database.Transaction();
        try {
            if (serializable && database.DBClient.DBInfo is PostgreInfo)
                await database.DBClient.NonQueryAsync(transaction, "SET TRANSACTION ISOLATION LEVEL SERIALIZABLE");
            return transaction;
        }
        catch {
            transaction.Dispose();
            throw;
        }
    }

    async Task CommitAsync(Transaction transaction, IReadOnlyList<ChangeRecord> changes) {
        if (changes.Count == 0) {
            transaction.Commit();
            return;
        }
        if (database.DBClient.DBInfo is PostgreInfo) {
            await PostgresChangeChannel.NotifyAsync(database, transaction, changes);
            transaction.Commit();
            return;
        }
        try {
            transaction.Commit();
        }
        catch {
            hub.Reset();
            throw;
        }
        hub.Publish(changes);
    }

    static void Close(Transaction transaction, NpgsqlConnection connection, bool failed) {
        try {
            transaction.Dispose();
        }
        catch (InvalidOperationException) when (connection != null && failed) {
            // Pooshit.Ocelot 0.25.0-preview.1 rolls back completed Npgsql transactions during disposal (#24312).
            transaction.DbTransaction.Dispose();
            connection.Dispose();
        }
    }
}
