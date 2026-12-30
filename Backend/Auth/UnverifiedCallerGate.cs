using Backend.Errors.Exceptions;

namespace Backend.Auth;

/// <summary>
/// limits how many callers without a verified identity use the database at once, the others wait without holding a thread
/// </summary>
public sealed class UnverifiedCallerGate : IDisposable {
    readonly SemaphoreSlim lookups = new(16);
    readonly SemaphoreSlim redemptions = new(4);

    /// <summary>
    /// runs a lookup for an unverified caller as soon as a lookup slot is free
    /// </summary>
    /// <typeparam name="T">result of the work</typeparam>
    /// <param name="work">work which uses the database</param>
    /// <param name="cancellationToken">ends the wait when the caller is gone</param>
    /// <returns>result of the work</returns>
    /// <exception cref="CallerGoneException">the caller was gone before a slot was free</exception>
    public Task<T> RunAsync<T>(Func<Task<T>> work, CancellationToken cancellationToken) =>
        RunAsync(lookups, work, cancellationToken);

    /// <summary>
    /// runs a redemption as soon as a redemption slot is free
    /// </summary>
    /// <typeparam name="T">result of the work</typeparam>
    /// <param name="work">work which uses the database</param>
    /// <param name="cancellationToken">ends the wait when the caller is gone</param>
    /// <returns>result of the work</returns>
    /// <exception cref="CallerGoneException">the caller was gone before a slot was free</exception>
    public Task<T> RunRedemptionAsync<T>(Func<Task<T>> work, CancellationToken cancellationToken) =>
        RunAsync(redemptions, work, cancellationToken);

    static async Task<T> RunAsync<T>(SemaphoreSlim slots, Func<Task<T>> work, CancellationToken cancellationToken) {
        try {
            await slots.WaitAsync(cancellationToken);
        } catch (OperationCanceledException) {
            throw new CallerGoneException(cancellationToken);
        }

        try {
            return await work();
        } finally {
            slots.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose() {
        lookups.Dispose();
        redemptions.Dispose();
    }
}
