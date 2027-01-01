namespace Backend.Models.ScriptRequests;

/// <summary>What happens to a line.</summary>
public enum ScriptLineKind {
    /// <summary>The line stays.</summary>
    Same,

    /// <summary>The line is new.</summary>
    Added,

    /// <summary>The line goes.</summary>
    Removed
}
