namespace Backend.Models.ScriptRequests;

/// <summary>A script which can be requested.</summary>
/// <param name="Text">The script text.</param>
/// <param name="Declaration">The declaration as written.</param>
/// <param name="Checks">The read declaration.</param>
public sealed record KnownScript(string Text, string Declaration, ScriptDeclaration Checks);
