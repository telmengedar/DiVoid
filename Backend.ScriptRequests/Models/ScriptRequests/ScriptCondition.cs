namespace Backend.Models.ScriptRequests;

/// <summary>A frozen condition of a call.</summary>
public sealed class ScriptCondition {
    /// <summary>The path to read, with its query.</summary>
    public string Path { get; set; }

    /// <summary>The names leading to the looked at field.</summary>
    public string[] Field { get; set; }

    /// <summary>The expectation: <c>value</c>, <c>empty</c>, <c>missing</c> or <c>count</c>.</summary>
    public string Expect { get; set; }

    /// <summary>The expected value as JSON text, the number of entries for <c>count</c>.</summary>
    public string Value { get; set; }

    /// <summary>Whether it states the old value of what the call writes.</summary>
    public bool OldValue { get; set; }
}
