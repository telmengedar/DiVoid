using Pooshit.Reflection;

namespace Backend.Models.ScriptRequests;

/// <summary>One line of the difference between the two texts of a file.</summary>
[ReflectType]
public sealed class ScriptDifferenceLine {
    /// <summary>What happens to the line.</summary>
    public ScriptLineKind Kind { get; set; }

    /// <summary>The line without its line feed.</summary>
    public string Text { get; set; }

    /// <summary>Whether the line is the last one of its text and no line feed follows it.</summary>
    public bool NoNewline { get; set; }
}
