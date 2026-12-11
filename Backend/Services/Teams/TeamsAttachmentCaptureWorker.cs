namespace Backend.Services.Teams;

/// <summary>One process-local capture loop; durable rows provide cross-instance recovery.</summary>
public sealed class TeamsAttachmentCaptureWorker(IServiceScopeFactory scopes, ILogger<TeamsAttachmentCaptureWorker> logger) : BackgroundService {
    static readonly SemaphoreSlim wake = new(0, 1);

    /// <summary>Wakes the reader after an observation transaction has committed.</summary>
    internal static void Wake() {
        if (wake.CurrentCount == 0)
            try { wake.Release(); } catch (SemaphoreFullException) { }
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken) {
        while (!stoppingToken.IsCancellationRequested) {
            try {
                using IServiceScope scope = scopes.CreateScope();
                TeamsAttachmentCaptureService captures = scope.ServiceProvider.GetRequiredService<TeamsAttachmentCaptureService>();
                TeamsMessageService teams = scope.ServiceProvider.GetRequiredService<TeamsMessageService>();
                if (await teams.ProcessFileTransferAsync(stoppingToken)) continue;
                await captures.ReconcileAsync(stoppingToken);
                await scope.ServiceProvider.GetRequiredService<TeamsMessageService>().CleanupAttachmentsAsync();
                if (await captures.CaptureNextAsync(stoppingToken)) continue;
            } catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception) {
                logger.LogWarning("Teams attachment capture scan failed; durable work remains pending.");
            }
            try { await wake.WaitAsync(TimeSpan.FromSeconds(1), stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }
}
