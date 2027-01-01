namespace Backend.Models.ScriptRequests;

/// <summary>The part of a script declaration which a request is checked against.</summary>
public sealed class ScriptDeclaration {
    /// <summary>The parameters, all of them required.</summary>
    public ScriptParameterDeclaration[] Parameters { get; set; } = [];

    /// <summary>How long a run may take, at most and by default ten minutes.</summary>
    public int TimeLimitSeconds { get; set; }

    /// <summary>The rows after which the result of a query is cut.</summary>
    public int MaximumRows { get; set; }

    /// <summary>The bytes of the result of a query after which it is cut.</summary>
    public int MaximumBytes { get; set; }

    /// <summary>Whether the run needs a GitHub token.</summary>
    public bool GithubToken { get; set; }

    /// <summary>Whether the token carries the right to change workflow files.</summary>
    public GitHubWorkflowsRight GithubWorkflows { get; set; }

    /// <summary>The address showing what goes live, with <c>{name}</c> placeholders of parameters.</summary>
    public string Link { get; set; }

    /// <summary>The kind of a free change, null for a known script.</summary>
    public string Kind { get; set; }

    /// <summary>The frozen access of a free change.</summary>
    public ScriptTarget Target { get; set; }

    /// <summary>What a changing query has to do, null for everything else.</summary>
    public ScriptChange Change { get; set; }
}
