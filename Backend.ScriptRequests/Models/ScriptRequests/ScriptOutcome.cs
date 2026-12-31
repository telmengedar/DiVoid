namespace Backend.Models.ScriptRequests;

/// <summary>How a run ended.</summary>
/// <param name="ExitCode">The exit code, null when the script did not end by itself.</param>
/// <param name="Output">The kept output: the first rows of a query, otherwise the end of what was written.</param>
/// <param name="Interrupted">Whether nobody knows how far the script got or whether what it sent took effect.</param>
/// <param name="Accepted">Whether every call of a free change was accepted, or the query was answered.</param>
/// <param name="Told">What the message says of a query in place of its output, null without it.</param>
public sealed record ScriptOutcome(int? ExitCode, string Output, bool Interrupted = false, bool Accepted = false, string Told = null);
