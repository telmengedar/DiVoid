namespace Backend.Services.ScriptRequests;

/// <summary>Counts the checks of steps each requester started in the last 24 hours, in memory.</summary>
/// <param name="clock">The time.</param>
public sealed class ScriptCheckQuota(TimeProvider clock) {

    /// <summary>The checks one requester may start within a window.</summary>
    public const int Maximum = 30;

    static readonly TimeSpan Window = TimeSpan.FromHours(24);

    readonly Dictionary<long, (DateTimeOffset Since, int Count)> taken = [];

    /// <summary>Takes one check of a requester.</summary>
    /// <param name="requesterId">Who asks.</param>
    /// <returns>False when none is left; the check must not be made.</returns>
    public bool TryTake(long requesterId) {
        lock (taken) {
            DateTimeOffset now = clock.GetUtcNow();
            (DateTimeOffset since, int count) = taken.GetValueOrDefault(requesterId);
            if (now - since >= Window)
                (since, count) = (now, 0);
            if (count >= Maximum)
                return false;

            taken[requesterId] = (since, count + 1);
            return true;
        }
    }
}
