using Backend.Models.ScriptRequests;

namespace Backend.Services.ScriptRequests;

/// <summary>Executes a script as a user without rights.</summary>
public interface IScriptRunner {

    /// <summary>Whether this process can start a script as the script user.</summary>
    /// <returns>False when it can not.</returns>
    bool CanSwitchUser();

    /// <summary>Whether the script user can read a file mounted below <c>/var/run/secrets</c>.</summary>
    /// <returns>True when it can.</returns>
    bool ReadsMountedSecrets();

    /// <summary>Runs a script within the limits and ends everything it started.</summary>
    /// <param name="run">What to run.</param>
    /// <param name="ct">Cancelled when the script has to stop now.</param>
    /// <returns>How it ended.</returns>
    Task<ScriptOutcome> RunAsync(ScriptRun run, CancellationToken ct);
}
