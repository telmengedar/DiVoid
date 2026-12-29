namespace Backend.Models.ScriptRequests;

/// <summary>What one script run may use.</summary>
public sealed record ScriptLimits {
    /// <summary>The user and group id the script runs as, used by nothing else.</summary>
    public int UserId { get; init; } = 47339;

    /// <summary>The memory all processes of a run may hold, less when the container has less free.</summary>
    public long MemoryBytes { get; init; } = 256L * 1024 * 1024;

    /// <summary>The memory of the container which a run never takes.</summary>
    public long ReserveBytes { get; init; } = 48L * 1024 * 1024;

    /// <summary>The disk space a run may fill.</summary>
    public long DiskBytes { get; init; } = 256L * 1024 * 1024;

    /// <summary>The files and folders a run may create.</summary>
    public long DiskEntries { get; init; } = 20000;

    /// <summary>The processes and threads the script user may have.</summary>
    public int Processes { get; init; } = 128;

    /// <summary>The length of the kept end of the output.</summary>
    public int OutputBytes { get; init; } = 32 * 1024;
}
