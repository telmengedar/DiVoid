namespace Backend.Models.ScriptRequests;

/// <summary>What one run executes.</summary>
/// <param name="Text">The script text.</param>
/// <param name="Arguments">The parameter values in the order of the declaration.</param>
/// <param name="TimeLimit">How long the run may take.</param>
/// <param name="Repository">The repository as owner/name the run needs a token for, null without one.</param>
/// <param name="Checkout">The clone the script runs in, null without one.</param>
/// <param name="Calls">The calls of a free change which runs instead of a script.</param>
/// <param name="Query">The query which runs instead of a script.</param>
/// <param name="Workflows">Whether the token carries the right to change workflow files.</param>
/// <param name="Files">The workflow files the script reads, null without them.</param>
public sealed record ScriptRun(string Text, string[] Arguments, TimeSpan TimeLimit, string Repository = null, ScriptCheckout Checkout = null,
    ScriptCallRun Calls = null, ScriptQueryRun Query = null, GitHubWorkflowsRight Workflows = GitHubWorkflowsRight.None,
    ScriptFile[] Files = null);
