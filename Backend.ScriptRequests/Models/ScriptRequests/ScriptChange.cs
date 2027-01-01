namespace Backend.Models.ScriptRequests;

/// <summary>What a changing statement has to do to be committed.</summary>
public sealed class ScriptChange {
    /// <summary>What happens to the rows, <c>insert</c>, <c>update</c> or <c>delete</c>.</summary>
    public string Kind { get; set; }

    /// <summary>The one table whose rows change, as <c>schema.name</c>.</summary>
    public string Table { get; set; }

    /// <summary>The number of rows which change.</summary>
    public long Rows { get; set; }
}
