namespace Backend.Models.ScriptRequests;

/// <summary>Where a script request stands.</summary>
public enum ScriptRequestState {
    /// <summary>No decision yet.</summary>
    Waiting,

    /// <summary>A releaser said No.</summary>
    Refused,

    /// <summary>Nobody decided in time.</summary>
    Expired,

    /// <summary>A releaser said Yes and the script has not ended.</summary>
    Running,

    /// <summary>The script ended with exit code 0.</summary>
    Succeeded,

    /// <summary>The script ended otherwise or was ended by a limit.</summary>
    Failed,

    /// <summary>Nobody knows how far the run got.</summary>
    Unknown,

    /// <summary>The requester took it back while it waited.</summary>
    Withdrawn
}
