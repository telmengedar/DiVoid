namespace Backend.Models.ScriptRequests;

/// <summary>The part of a script declaration which a request is checked against.</summary>
public sealed class ScriptDeclaration {
    /// <summary>The parameters, all of them required.</summary>
    public ScriptParameterDeclaration[] Parameters { get; set; } = [];

    /// <summary>How long a run may take, at most and by default ten minutes.</summary>
    public int TimeLimitSeconds { get; set; }

    /// <summary>Whether the run needs a GitHub token.</summary>
    public bool GithubToken { get; set; }

    /// <summary>The address showing what goes live, with <c>{name}</c> placeholders of parameters.</summary>
    public string Link { get; set; }
}
