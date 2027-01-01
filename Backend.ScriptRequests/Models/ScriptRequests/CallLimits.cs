namespace Backend.Models.ScriptRequests;

/// <summary>What the calls of one free change may use.</summary>
public sealed record CallLimits {
    /// <summary>How long one call may take.</summary>
    public TimeSpan Call { get; init; } = TimeSpan.FromSeconds(120);

    /// <summary>How long all calls of a run may take.</summary>
    public TimeSpan Run { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>How long the check of the steps of a new request may take.</summary>
    public TimeSpan Check { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>The length of an answer which is still read.</summary>
    public int AnswerBytes { get; init; } = 1024 * 1024;
}
