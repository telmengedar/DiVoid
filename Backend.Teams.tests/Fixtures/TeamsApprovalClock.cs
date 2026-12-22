namespace Backend.tests.Fixtures;

/// <summary>A controlled UTC clock for native approval expiry checks.</summary>
public sealed class TeamsApprovalClock : TimeProvider {
    /// <summary>The current synthetic server time.</summary>
    public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;

    /// <inheritdoc />
    public override DateTimeOffset GetUtcNow() => Now;
}
