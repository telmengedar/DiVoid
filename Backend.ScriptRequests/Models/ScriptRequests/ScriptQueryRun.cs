namespace Backend.Models.ScriptRequests;

/// <summary>The query of a released request.</summary>
/// <param name="Access">The configured access the database is read with.</param>
/// <param name="Query">The frozen query.</param>
public sealed record ScriptQueryRun(ScriptAccess Access, string Query);
