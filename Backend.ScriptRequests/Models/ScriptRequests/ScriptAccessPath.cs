namespace Backend.Models.ScriptRequests;

/// <summary>One allowed method and path of an access, with its limits.</summary>
public sealed class ScriptAccessPath {
    /// <summary>The method.</summary>
    public string Method { get; set; }

    /// <summary>The path, in which <c>*</c> stands for exactly one segment.</summary>
    public string Path { get; set; }

    /// <summary>Whether the line allows changing one field of a record, and no plain call.</summary>
    public bool ChangeField { get; set; }

    /// <summary>Whether what is written keeps working until it is changed again.</summary>
    public bool KeepsWorking { get; set; }

    /// <summary>A fixed line the page shows with every step of this line.</summary>
    public string Note { get; set; }

    /// <summary>The body field which may only have the listed values and names the change.</summary>
    public string ValueField { get; set; }

    /// <summary>The allowed values of <see cref="ValueField"/>.</summary>
    public string[] Values { get; set; }

    /// <summary>The body fields which have to be present and not empty.</summary>
    public string[] Require { get; set; }

    /// <summary>The body field which has to be a number, whose negative values need <see cref="NegativeRequiresTrue"/>.</summary>
    public string NegativeField { get; set; }

    /// <summary>The body field which has to be <c>true</c> when <see cref="NegativeField"/> is negative.</summary>
    public string NegativeRequiresTrue { get; set; }

    /// <summary>The only targets the JSON Patch list of the body may name.</summary>
    public string[] PatchPaths { get; set; }

    /// <summary>Whether every target of the JSON Patch list needs a condition on its old value.</summary>
    public bool RequireOldValue { get; set; }
}
