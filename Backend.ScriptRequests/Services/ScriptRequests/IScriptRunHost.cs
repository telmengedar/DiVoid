using Backend.Models.ScriptRequests;

namespace Backend.Services.ScriptRequests;

/// <summary>Holds the one run of this process.</summary>
public interface IScriptRunHost {

    /// <summary>Takes the place of the one run.</summary>
    /// <returns>False while a script runs or DiVoid stops.</returns>
    bool TryReserve();

    /// <summary>Gives a taken place back without a run.</summary>
    void Release();

    /// <summary>Starts the run of a request in the taken place, which is free again when it ended.</summary>
    /// <param name="id">The request.</param>
    /// <param name="run">What to run.</param>
    void Start(long id, ScriptRun run);
}
