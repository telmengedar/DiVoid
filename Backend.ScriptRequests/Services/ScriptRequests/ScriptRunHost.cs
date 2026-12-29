using Backend.Models.ScriptRequests;

namespace Backend.Services.ScriptRequests;

/// <inheritdoc cref="IScriptRunHost" />
public sealed class ScriptRunHost(IScriptRunner runner, IServiceScopeFactory scopes, ILogger<ScriptRunHost> logger)
    : IScriptRunHost, IHostedService, IDisposable {
    readonly CancellationTokenSource stopping = new();
    Task current = Task.CompletedTask;
    int taken;

    /// <inheritdoc />
    public bool TryReserve() => !stopping.IsCancellationRequested && Interlocked.CompareExchange(ref taken, 1, 0) == 0;

    /// <inheritdoc />
    public void Release() => Interlocked.Exchange(ref taken, 0);

    /// <inheritdoc />
    public void Start(long id, ScriptRun run) => current = Task.Run(() => RunAsync(id, run));

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken cancellationToken) {
        await stopping.CancelAsync();
        await current.WaitAsync(cancellationToken);
    }

    /// <inheritdoc />
    public void Dispose() => stopping.Dispose();

    async Task RunAsync(long id, ScriptRun run) {
        try {
            logger.LogInformation("event=script-request.run.started id={Id}", id);
            ScriptOutcome outcome;
            try {
                outcome = await runner.RunAsync(run, stopping.Token);
            } catch (Exception exception) {
                logger.LogError(exception, "event=script-request.run.failed id={Id}", id);
                outcome = new(null, "[DiVoid lost the run]", true);
            }

            using IServiceScope scope = scopes.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IScriptRequestService>().FinishAsync(id, outcome);
            logger.LogInformation("event=script-request.run.ended id={Id} exit={ExitCode}", id, outcome.ExitCode);
        } catch (Exception exception) {
            logger.LogError(exception, "event=script-request.run.unsaved id={Id}", id);
        } finally {
            Release();
        }
    }
}
