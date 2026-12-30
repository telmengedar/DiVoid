using System.Collections.Concurrent;
using Backend.Models.ScriptRequests;
using Backend.Services.ScriptRequests;

namespace Backend.tests.Fixtures;

/// <summary>Takes the runs instead of starting processes; a test ends each run.</summary>
public sealed class FakeScriptRunner : IScriptRunner {
    TaskCompletionSource<ScriptOutcome>? current;

    /// <summary>What was started.</summary>
    public ConcurrentQueue<ScriptRun> Runs { get; } = new();

    /// <summary>Whether this runner can switch the user.</summary>
    public bool Switches { get; init; } = true;

    /// <summary>Whether the script user of this runner reads a mounted secret.</summary>
    public bool ReadsSecrets { get; init; }

    /// <inheritdoc />
    public bool CanSwitchUser() => Switches;

    /// <inheritdoc />
    public bool ReadsMountedSecrets() => ReadsSecrets;

    /// <inheritdoc />
    public Task<ScriptOutcome> RunAsync(ScriptRun run, CancellationToken ct) {
        TaskCompletionSource<ScriptOutcome> mine = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ct.Register(() => mine.TrySetResult(new(null, "stopped", true)));
        current = mine;
        Runs.Enqueue(run);
        return mine.Task;
    }

    /// <summary>Ends the run which was started last.</summary>
    /// <param name="outcome">How it ends.</param>
    public void End(ScriptOutcome outcome) => current!.TrySetResult(outcome);

    /// <summary>Lets the run which was started last throw.</summary>
    public void Fail() => current!.TrySetException(new IOException("the runner failed"));
}
