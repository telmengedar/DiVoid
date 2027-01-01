using Pooshit.Reflection;

namespace Backend.Models.ScriptRequests;

/// <summary>What a caller asks to run.</summary>
[ReflectType]
public sealed class ScriptRequestParameters {
    /// <summary>The name of the known script.</summary>
    public string Script { get; set; }

    /// <summary>The parameter values by name.</summary>
    public Dictionary<string, string> Parameters { get; set; }

    /// <summary>The workflow files of a script which takes them.</summary>
    public ScriptFile[] Files { get; set; }

    /// <summary>The name of the access a free change or a query uses.</summary>
    public string Access { get; set; }

    /// <summary>The steps of a free change.</summary>
    public ScriptStepParameters[] Steps { get; set; }

    /// <summary>The query which reads a database, or the statement which changes it.</summary>
    public string Query { get; set; }

    /// <summary>The table a changing query changes, as <c>schema.name</c>.</summary>
    public string Table { get; set; }

    /// <summary>The number of rows a changing query changes.</summary>
    public long? Rows { get; set; }

    /// <summary>Why the run is asked for.</summary>
    public string Reason { get; set; }

    /// <summary>An optional subject which prefixes the answer.</summary>
    public string Subject { get; set; }
}
