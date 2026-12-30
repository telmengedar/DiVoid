namespace Backend.Models.ScriptRequests;

/// <summary>One frozen step of a free change, as it is shown and sent.</summary>
public sealed class ScriptStep {
    /// <summary>The form: <c>call</c> or <c>change</c>.</summary>
    public string Form { get; set; }

    /// <summary>The method which is sent.</summary>
    public string Method { get; set; }

    /// <summary>The path with its query.</summary>
    public string Path { get; set; }

    /// <summary>The title of the card when the access names one, otherwise null.</summary>
    public string Title { get; set; }

    /// <summary>The body of a call as sent, null without one.</summary>
    public string Body { get; set; }

    /// <summary>The conditions of a call.</summary>
    public ScriptCondition[] Conditions { get; set; }

    /// <summary>The field a change writes.</summary>
    public string[] Field { get; set; }

    /// <summary>The value a change expects as JSON text, null when the field is missing.</summary>
    public string Old { get; set; }

    /// <summary>The value a change writes as JSON text.</summary>
    public string New { get; set; }

    /// <summary>Whether what is written keeps working until it is changed again.</summary>
    public bool KeepsWorking { get; set; }

    /// <summary>The fixed lines of the access for this step.</summary>
    public string[] Notes { get; set; }
}
