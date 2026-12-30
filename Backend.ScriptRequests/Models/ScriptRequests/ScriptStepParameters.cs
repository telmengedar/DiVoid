using Pooshit.Reflection;

namespace Backend.Models.ScriptRequests;

/// <summary>One step a free change asks for: a call, or changing one field of a record.</summary>
[ReflectType]
public sealed class ScriptStepParameters {
    /// <summary>The method of a call.</summary>
    public string Method { get; set; }

    /// <summary>The path of the call or of the record, with its query.</summary>
    public string Path { get; set; }

    /// <summary>The body of a call as JSON text, null without one.</summary>
    public string Body { get; set; }

    /// <summary>What has to hold before the call is sent.</summary>
    public ScriptConditionParameters[] Conditions { get; set; }

    /// <summary>The names leading to the one field to change; names the change form.</summary>
    public string[] Field { get; set; }

    /// <summary>The value the field has now as JSON text, null when the field is missing.</summary>
    public string Old { get; set; }

    /// <summary>The new value of the field as JSON text.</summary>
    public string New { get; set; }
}
