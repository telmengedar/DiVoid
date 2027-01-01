using Pooshit.Reflection;

namespace Backend.Models.ScriptRequests;

/// <summary>The difference one file of a request makes.</summary>
[ReflectType]
public sealed class ScriptFileDifference {
    /// <summary>The path in the repository.</summary>
    public string Path { get; set; }

    /// <summary>What happens to the file.</summary>
    public ScriptFileChange Change { get; set; }

    /// <summary>Every line of both texts in order.</summary>
    public ScriptDifferenceLine[] Lines { get; set; }
}
