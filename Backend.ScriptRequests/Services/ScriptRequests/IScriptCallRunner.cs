using Backend.Models.ScriptRequests;

namespace Backend.Services.ScriptRequests;

/// <summary>Sends the calls of a released free change.</summary>
public interface IScriptCallRunner {

    /// <summary>Checks the conditions and sends every call at most once, in order, until one is not accepted.</summary>
    /// <param name="id">The request.</param>
    /// <param name="run">The calls.</param>
    /// <param name="save">Saves the progress before a call; the call is not sent when it answers false or throws.</param>
    /// <param name="ct">Cancelled when the run has to stop now.</param>
    /// <returns>How it ended.</returns>
    Task<ScriptOutcome> RunAsync(long id, ScriptCallRun run, Func<string, Task<bool>> save, CancellationToken ct);
}
