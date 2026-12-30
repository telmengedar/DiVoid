using Pooshit.Reflection;

namespace Backend.Models.ScriptRequests;

/// <summary>What a read has to answer before a call is sent.</summary>
[ReflectType]
public sealed class ScriptConditionParameters {
    /// <summary>The path to read, with its query.</summary>
    public string Path { get; set; }

    /// <summary>The names leading to the looked at field, empty for the whole answer.</summary>
    public string[] Field { get; set; }

    /// <summary>The expectation: <c>value</c>, <c>empty</c>, <c>missing</c> or <c>count</c>.</summary>
    public string Expect { get; set; }

    /// <summary>The expected value as JSON text for <c>value</c>, the number of entries for <c>count</c>.</summary>
    public string Value { get; set; }
}
