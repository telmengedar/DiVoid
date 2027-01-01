using Backend.Models.ScriptRequests;

namespace Backend.Services.ScriptRequests;

/// <summary>Reads and sends the calls of a free change.</summary>
public interface IScriptCallRunner {

    /// <summary>Logs in and reads whether the conditions and old values fit now; sends nothing else.</summary>
    /// <param name="check">What the failure lines of this check carry as their id.</param>
    /// <param name="access">The access of the steps.</param>
    /// <param name="steps">The frozen steps.</param>
    /// <returns>The numbers of the steps which do not fit or could not be read, null when the check could not be finished.</returns>
    Task<int[]> CheckAsync(Guid check, ScriptAccess access, ScriptStep[] steps);

    /// <summary>Checks the conditions and sends every call at most once, in order, until one is not accepted.</summary>
    /// <param name="id">The request.</param>
    /// <param name="run">The calls.</param>
    /// <param name="save">Saves the progress before a call; the call is not sent when it answers false or throws.</param>
    /// <param name="ct">Cancelled when the run has to stop now.</param>
    /// <returns>How it ended.</returns>
    Task<ScriptOutcome> RunAsync(long id, ScriptCallRun run, Func<string, Task<bool>> save, CancellationToken ct);
}
