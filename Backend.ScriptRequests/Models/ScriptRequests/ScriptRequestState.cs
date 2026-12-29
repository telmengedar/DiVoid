namespace Backend.Models.ScriptRequests;

/// <summary>Where a script request stands.</summary>
public enum ScriptRequestState {
    /// <summary>No decision yet.</summary>
    Waiting,

    /// <summary>A releaser said No.</summary>
    Refused,

    /// <summary>Nobody decided in time.</summary>
    Expired
}
