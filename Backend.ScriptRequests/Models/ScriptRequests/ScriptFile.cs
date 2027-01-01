using Pooshit.Reflection;

namespace Backend.Models.ScriptRequests;

/// <summary>One workflow file a request changes.</summary>
[ReflectType]
public sealed class ScriptFile {
    /// <summary>The path in the repository.</summary>
    public string Path { get; set; }

    /// <summary>The complete text the file has now, empty for a new file.</summary>
    public string OldText { get; set; }

    /// <summary>The complete text the file gets, empty to delete it.</summary>
    public string NewText { get; set; }
}
