using Backend.Models.ScriptRequests;

namespace Backend.Services.ScriptRequests;

/// <summary>Reads or changes a database with the query of a released request.</summary>
public interface IScriptQueryRunner {

    /// <summary>Runs one statement: a reading one is never committed, a changing one only when it changed what it states.</summary>
    /// <param name="id">The request.</param>
    /// <param name="run">The query.</param>
    /// <param name="ct">Cancelled when the run has to stop now.</param>
    /// <returns>How it ended, with the result, the numbers or the error as output.</returns>
    Task<ScriptOutcome> RunAsync(long id, ScriptQueryRun run, CancellationToken ct);
}
