namespace Backend.Models.ScriptRequests;

/// <summary>Whether the token of a run carries the right to change workflow files.</summary>
public enum GitHubWorkflowsRight {
    /// <summary>The token never carries it.</summary>
    None,

    /// <summary>The token carries it when the app holds it for the repository.</summary>
    IfGranted,

    /// <summary>The run is not started without it.</summary>
    Required
}
