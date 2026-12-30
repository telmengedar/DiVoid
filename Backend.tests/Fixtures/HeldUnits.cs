#nullable enable
using Backend.Services.Transactions;

namespace Backend.tests.Fixtures;

/// <summary>
/// units of work which occupy slots of a runner until they are released
/// </summary>
public sealed class HeldUnits {
    readonly TaskCompletionSource release;
    readonly Task<bool>[] units;

    HeldUnits(TaskCompletionSource release, Task<bool>[] units) {
        this.release = release;
        this.units = units;
    }

    /// <summary>
    /// occupies slots of a runner with units which touch no database
    /// </summary>
    /// <param name="runner">runner whose slots are taken</param>
    /// <param name="client">client of the database of the runner</param>
    /// <param name="count">number of slots to take, all of them by default</param>
    /// <returns>the held units</returns>
    public static HeldUnits Take(UnitOfWorkRunner runner, DetachingClient client, int count = UnitOfWorkRunner.ConcurrentUnits) {
        client.Detach(count);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool>[] units = Enumerable.Range(0, count).Select(_ => runner.RunAsync(async _ => {
            await release.Task;
            return true;
        })).ToArray();
        return new(release, units);
    }

    /// <summary>
    /// lets every held unit finish
    /// </summary>
    /// <returns>completes when all of them gave their slot back</returns>
    public Task ReleaseAsync() {
        release.TrySetResult();
        return Task.WhenAll(units);
    }
}
