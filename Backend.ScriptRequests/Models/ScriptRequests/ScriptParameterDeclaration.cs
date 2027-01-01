namespace Backend.Models.ScriptRequests;

/// <summary>One parameter of a known script and its allowed form.</summary>
public sealed class ScriptParameterDeclaration {
    /// <summary>The name.</summary>
    public string Name { get; set; }

    /// <summary>The regular expression the whole value matches.</summary>
    public string Pattern { get; set; }

    /// <summary>Whether the value is one of the repositories of the setting instead.</summary>
    public bool Repository { get; set; }

    /// <summary>Whether the value is the list of workflow files of the request instead.</summary>
    public bool WorkflowFiles { get; set; }
}
