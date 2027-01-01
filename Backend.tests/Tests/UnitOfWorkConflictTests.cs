#nullable enable
using Backend.Errors.Exceptions;
using Backend.Services.ChangeStreams;
using Backend.Services.Transactions;
using Backend.tests.Fixtures;
using Npgsql;

namespace Backend.tests.Tests;

/// <summary>Checks which database aborts a unit of work reports as a busy database.</summary>
[TestFixture, Parallelizable]
public class UnitOfWorkConflictTests {
    static async Task<(Exception Failure, int Attempts)> Fail(string sqlState, bool serializable) {
        using DatabaseFixture database = new();
        UnitOfWorkRunner runner = new(database.EntityManager, new ChangeHub(), []);
        int attempts = 0;
        Exception? failure = null;
        try {
            await runner.RunAsync<bool>(_ => {
                attempts++;
                throw new PostgresException("conflict", "ERROR", "ERROR", sqlState);
            }, serializable);
        }
        catch (Exception exception) {
            failure = exception;
        }

        return (failure!, attempts);
    }

    [TestCase(PostgresErrorCodes.SerializationFailure, 8), Parallelizable]
    [TestCase(PostgresErrorCodes.OutOfMemory, 1)]
    [TestCase(PostgresErrorCodes.DeadlockDetected, 1)]
    [Description("An abort of a unit which is not serializable keeps its own failure")]
    public async Task RunAsync_ConflictInPlainUnit_IsNotTranslated(string sqlState, int expectedAttempts) {
        (Exception failure, int attempts) = await Fail(sqlState, false);

        Assert.That(attempts, Is.EqualTo(expectedAttempts));
        Assert.That(failure, Is.InstanceOf<PostgresException>());
        Assert.That(((PostgresException)failure).SqlState, Is.EqualTo(sqlState));
    }

    [TestCase(PostgresErrorCodes.SerializationFailure, 8), Parallelizable]
    [TestCase(PostgresErrorCodes.OutOfMemory, 1)]
    [TestCase(PostgresErrorCodes.DeadlockDetected, 1)]
    [Description("An abort of a serializable unit because of other writes is a busy database which names its cause")]
    public async Task RunAsync_ConflictInSerializableUnit_IsBusyWithCause(string sqlState, int expectedAttempts) {
        (Exception failure, int attempts) = await Fail(sqlState, true);

        Assert.That(attempts, Is.EqualTo(expectedAttempts));
        Assert.That(failure, Is.InstanceOf<DatabaseBusyException>());
        Assert.That((failure.InnerException as PostgresException)?.SqlState, Is.EqualTo(sqlState));
    }
}
