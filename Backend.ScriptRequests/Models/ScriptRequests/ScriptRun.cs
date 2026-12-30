namespace Backend.Models.ScriptRequests;

/// <summary>What one run executes.</summary>
/// <param name="Text">The script text.</param>
/// <param name="Arguments">The parameter values in the order of the declaration.</param>
/// <param name="TimeLimit">How long the run may take.</param>
public sealed record ScriptRun(string Text, string[] Arguments, TimeSpan TimeLimit);
