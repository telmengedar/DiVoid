namespace Backend.Models.ScriptRequests;

/// <summary>The query of a released request.</summary>
/// <param name="Access">The configured access the database is reached with.</param>
/// <param name="Query">The frozen query.</param>
/// <param name="Change">What a changing query has to do, null for a reading one.</param>
public sealed record ScriptQueryRun(ScriptAccess Access, string Query, ScriptChange Change = null);
