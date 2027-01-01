namespace Backend.Services.ScriptRequests;

/// <summary>Holds the one check of steps of this process and counts the checks of each requester, in memory.</summary>
/// <param name="clock">The time.</param>
public sealed class ScriptCheckQuota(TimeProvider clock) {

    /// <summary>The checks one requester may start within a window.</summary>
    public const int Maximum = 30;

    static readonly TimeSpan Window = TimeSpan.FromHours(24);

    readonly Dictionary<long, (DateTimeOffset Since, int Count)> taken = [];
    int reserved;

    /// <summary>Takes the place of the one check.</summary>
    /// <returns>False while another check runs.</returns>
    public bool TryReserve() => Interlocked.CompareExchange(ref reserved, 1, 0) == 0;

    /// <summary>Gives the place back.</summary>
    public void Release() => Interlocked.Exchange(ref reserved, 0);

    /// <summary>Counts one check of a requester; only the holder of the place may call it.</summary>
    /// <param name="requesterId">Who asks.</param>
    /// <returns>False when none is left; the check must not be made.</returns>
    public bool TryTake(long requesterId) {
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
