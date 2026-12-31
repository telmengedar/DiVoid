namespace Backend.Models.ScriptRequests;

/// <summary>What one reading query may use.</summary>
public sealed record QueryLimits {
    /// <summary>How long the run may take as a whole.</summary>
    public TimeSpan Run { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>How long the connection has to end once the run is over or its time has passed, before DiVoid cuts it.</summary>
    public TimeSpan Close { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>How long the query waits for a lock.</summary>
    public TimeSpan LockWait { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>The rows after which the result is cut.</summary>
    public int Rows { get; init; } = 200;

    /// <summary>The length of the result after which it is cut.</summary>
    public int Bytes { get; init; } = 32 * 1024;
}
