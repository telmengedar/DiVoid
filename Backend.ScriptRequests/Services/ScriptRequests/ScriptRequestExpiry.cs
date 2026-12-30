namespace Backend.Services.ScriptRequests;

/// <summary>Ends overdue script requests at start and every minute.</summary>
public sealed class ScriptRequestExpiry(IServiceScopeFactory scopes, TimeProvider clock, ILogger<ScriptRequestExpiry> logger) : BackgroundService {

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken) {
        using PeriodicTimer timer = new(TimeSpan.FromMinutes(1), clock);
        do {
            try {
                using IServiceScope scope = scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<IScriptRequestService>().ExpireAsync(stoppingToken);
            } catch (Exception exception) when (!stoppingToken.IsCancellationRequested) {
                logger.LogError(exception, "event=script-requests.expiry.failed");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
