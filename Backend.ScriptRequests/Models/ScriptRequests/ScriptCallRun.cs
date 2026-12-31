namespace Backend.Models.ScriptRequests;

/// <summary>The calls of a released free change.</summary>
/// <param name="Access">The configured access the calls are made with.</param>
/// <param name="Steps">The frozen steps.</param>
public sealed record ScriptCallRun(ScriptAccess Access, ScriptStep[] Steps);
