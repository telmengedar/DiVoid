namespace Backend.Models.ScriptRequests;

/// <summary>The part of an access which a request freezes, without secrets and token endpoint.</summary>
public sealed class ScriptTarget {
    /// <summary>The name of the access.</summary>
    public string Name { get; set; }

    /// <summary>What the page calls the access.</summary>
    public string Description { get; set; }

    /// <summary>The origin the calls go to.</summary>
    public string Address { get; set; }

    /// <summary>The user the calls are made as, null without one.</summary>
    public string User { get; set; }

    /// <summary>The allowed calls.</summary>
    public ScriptAccessPath[] Paths { get; set; }
}
