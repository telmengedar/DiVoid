#nullable enable
using System.Data;
using System.Data.Common;
using Backend.Errors.Exceptions;
using Backend.Services.ChangeStreams;
using Backend.Services.Transactions;
using Backend.tests.Fixtures;
using Moq;
using Moq.Protected;
using Npgsql;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Info;

namespace Backend.tests.Tests;

/// <summary>Checks the limit on concurrent units of work of one runner.</summary>
[TestFixture, Parallelizable]
public class UnitOfWorkLimitTests {
    static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    static (UnitOfWorkRunner Runner, DetachingClient Client) CreateRunner(DatabaseFixture database) {
        EntityManager entities = new(DetachingClient.Wrap(database.EntityManager.DBClient, out DetachingClient client));
        return (new UnitOfWorkRunner(entities, new ChangeHub(), []), client);
    }

    static UnitOfWorkRunner CreateRunnerCommitting(Action commit) {
        Mock<DbTransaction> transaction = new();
        transaction.Setup(t => t.Commit()).Callback(commit);
        Mock<DbConnection> connection = new();
        connection.Protected().Setup<DbTransaction>("BeginDbTransaction", ItExpr.IsAny<IsolationLevel>()).Returns(transaction.Object);
        return new(new EntityManager(ClientFactory.Create(connection.Object, new SQLiteInfo())), new ChangeHub(), []);
    }

    [Test, Parallelizable]
    [Description("A unit which has to wait gets a pending task back and has not started")]
    public async Task RunAsync_AllSlotsTaken_ReturnsPendingTask() {
        using DatabaseFixture database = new();
        (UnitOfWorkRunner runner, DetachingClient client) = CreateRunner(database);
        HeldUnits held = HeldUnits.Take(runner, client);
        bool started = false;

        Task<bool> waiting = runner.RunAsync(_ => Task.FromResult(started = true));
        bool pending = !waiting.IsCompleted && !started;
        await held.ReleaseAsync();

        Assert.That(pending, Is.True);
        Assert.That(await waiting.WaitAsync(Patience), Is.True);
    }

    [Test, Parallelizable]
    [Description("A unit gives its slot back however it ends")]
    public async Task RunAsync_UnitEnds_NextWaiterRuns([Values("success", "failure", "cancellation")] string ending) {
        using DatabaseFixture database = new();
        (UnitOfWorkRunner runner, DetachingClient client) = CreateRunner(database);
        HeldUnits held = HeldUnits.Take(runner, client, UnitOfWorkRunner.ConcurrentUnits - 1);
        client.Detach(2);
        using CancellationTokenSource caller = new();
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool> last = runner.RunAsync(async _ => {
            await release.Task;
            return true;
        }, false, caller.Token);
        Task<bool> waiting = runner.RunAsync(_ => Task.FromResult(true));
        Assert.That(waiting.IsCompleted, Is.False);

        if (ending == "cancellation")
            caller.Cancel();
        if (ending == "failure")
            release.SetException(new InvalidOperationException("unit failed"));
        else
            release.SetResult();

        Assert.That(await waiting.WaitAsync(Patience), Is.True);
        Assert.That(last.IsCompletedSuccessfully, Is.EqualTo(ending == "success"));
        await held.ReleaseAsync();
    }

    [Test, Parallelizable]
    [Description("A retried unit keeps its slot over all attempts")]
    public async Task RunAsync_UnitRetries_KeepsItsSlot() {
        using DatabaseFixture database = new();
        (UnitOfWorkRunner runner, DetachingClient client) = CreateRunner(database);
        HeldUnits held = HeldUnits.Take(runner, client, UnitOfWorkRunner.ConcurrentUnits - 1);
        client.Detach(3);
        TaskCompletionSource secondAttempt = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int attempts = 0;
        Task<bool> retried = runner.RunAsync(async _ => {
            if (++attempts == 1)
                throw new PostgresException("conflict", "ERROR", "ERROR", PostgresErrorCodes.SerializationFailure);
            secondAttempt.SetResult();
            await release.Task;
            return true;
        });
        Task<bool> waiting = runner.RunAsync(_ => Task.FromResult(true));

        await secondAttempt.Task.WaitAsync(Patience);
        bool stillWaiting = !waiting.IsCompleted;
        release.SetResult();

        Assert.That(stillWaiting, Is.True);
        Assert.That(await retried.WaitAsync(Patience), Is.True);
        Assert.That(await waiting.WaitAsync(Patience), Is.True);
        await held.ReleaseAsync();
    }

    [Test, Parallelizable]
    [Description("A caller which leaves the queue never runs its work")]
    public async Task RunAsync_CallerGoneWhileWaiting_ThrowsWithoutRunning() {
        using DatabaseFixture database = new();
        (UnitOfWorkRunner runner, DetachingClient client) = CreateRunner(database);
        HeldUnits held = HeldUnits.Take(runner, client);
        using CancellationTokenSource caller = new();
        bool ran = false;
        Task<bool> waiting = runner.RunAsync(_ => Task.FromResult(ran = true), false, caller.Token);
        Assert.That(waiting.IsCompleted, Is.False);

        caller.Cancel();

        Assert.ThrowsAsync<CallerGoneException>(() => waiting.WaitAsync(Patience));
        await held.ReleaseAsync();
        Assert.That(ran, Is.False);
    }

    [Test, Parallelizable]
    [Description("A caller which leaves while its work runs ends as gone")]
    public void RunAsync_CallerGoneWhileRunning_ThrowsCallerGone() {
        using DatabaseFixture database = new();
        (UnitOfWorkRunner runner, _) = CreateRunner(database);
        using CancellationTokenSource caller = new();

        Task<bool> running = runner.RunAsync(_ => {
            caller.Cancel();
            return Task.FromResult(true);
        }, false, caller.Token);

        Assert.ThrowsAsync<CallerGoneException>(() => running.WaitAsync(Patience));
    }

    [Test, Parallelizable]
    [Description("A cancellation of the work itself is not taken for a caller which left")]
    public void RunAsync_CancellationOfTheWork_IsNotACallerGone() {
        using DatabaseFixture database = new();
        (UnitOfWorkRunner runner, _) = CreateRunner(database);
        using CancellationTokenSource caller = new();

        Task<bool> running = runner.RunAsync(_ => Task.FromException<bool>(new OperationCanceledException()), false, caller.Token);

        Assert.ThrowsAsync<OperationCanceledException>(() => running.WaitAsync(Patience));
    }

    [Test, Parallelizable]
    [Description("A caller which leaves during the commit gets the result of its committed work")]
    public async Task RunAsync_CallerGoneDuringCommit_ReturnsResult() {
        using CancellationTokenSource caller = new();
        UnitOfWorkRunner runner = CreateRunnerCommitting(caller.Cancel);

        bool result = await runner.RunAsync(_ => Task.FromResult(true), false, caller.Token).WaitAsync(Patience);

        Assert.That(caller.IsCancellationRequested, Is.True);
        Assert.That(result, Is.True);
    }

    [Test, Parallelizable]
    [Description("A commit which fails after the caller left is reported as that failure")]
    public void RunAsync_CommitFailsAfterCallerGone_KeepsTheFailure() {
        using CancellationTokenSource caller = new();
        UnitOfWorkRunner runner = CreateRunnerCommitting(() => {
            caller.Cancel();
            throw new IOException("commit outcome unknown");
        });

        Task<bool> committing = runner.RunAsync(_ => Task.FromResult(true), false, caller.Token);

        Assert.ThrowsAsync<IOException>(() => committing.WaitAsync(Patience));
        Assert.That(caller.IsCancellationRequested, Is.True);
    }
}
