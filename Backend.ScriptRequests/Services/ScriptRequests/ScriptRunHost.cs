using Backend.Models.ScriptRequests;

namespace Backend.Services.ScriptRequests;

/// <inheritdoc cref="IScriptRunHost" />
public sealed class ScriptRunHost(IScriptRunner runner, IScriptCallRunner calls, IScriptQueryRunner queries, IGitHubApp gitHub, IServiceScopeFactory scopes,
    ILogger<ScriptRunHost> logger) : IScriptRunHost, IHostedService, IDisposable {
    static readonly TimeSpan GitHubBudget = TimeSpan.FromSeconds(15);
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
                outcome = run.Calls != null ? await calls.RunAsync(id, run.Calls, progress => SaveAsync(id, progress), stopping.Token)
                    : run.Query != null ? await queries.RunAsync(id, run.Query, stopping.Token)
                    : run.Repository == null ? await runner.RunAsync(run, stopping.Token) : await RunInRepositoryAsync(id, run);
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

    async Task<bool> SaveAsync(long id, string progress) {
        using IServiceScope scope = scopes.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IScriptRequestService>().NoteAsync(id, progress);
    }

    async Task<ScriptOutcome> RunInRepositoryAsync(long id, ScriptRun run) {
        ScriptCheckout checkout;
        try {
            using CancellationTokenSource budget = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token);
            budget.CancelAfter(GitHubBudget);
            checkout = await gitHub.CheckoutAsync(run.Repository, run.Workflows, budget.Token);
        } catch (Exception exception) {
            logger.LogError(exception, "event=script-request.token.refused id={Id}", id);
            string right = run.Workflows == GitHubWorkflowsRight.Required ? " with the right to change workflows" : "";
            return new(null, $"[DiVoid did not start the script: no GitHub token{right}]");
        }

        try {
            return await runner.RunAsync(run with { Checkout = checkout }, stopping.Token);
        } finally {
            await RevokeAsync(id, checkout);
        }
    }

    async Task RevokeAsync(long id, ScriptCheckout checkout) {
        try {
            using CancellationTokenSource budget = new(GitHubBudget);
            await gitHub.RevokeAsync(checkout, budget.Token);
        } catch (Exception exception) {
            logger.LogError(exception, "event=script-request.token.unrevoked id={Id}", id);
        }
    }
}
