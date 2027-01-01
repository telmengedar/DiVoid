namespace Backend.Models.ScriptRequests;

/// <summary>What happens to a file.</summary>
public enum ScriptFileChange {
    /// <summary>The file is new.</summary>
    Added,

    /// <summary>The file gets another text.</summary>
    Changed,

    /// <summary>The file is removed.</summary>
    Deleted
}
