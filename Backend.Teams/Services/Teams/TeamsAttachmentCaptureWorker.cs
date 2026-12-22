namespace Backend.Services.Teams;

/// <summary>One process-local capture loop; durable rows provide cross-instance recovery.</summary>
/// <param name="scopes">The application service scopes.</param>
/// <param name="logger">The worker failure logger.</param>
public sealed class TeamsAttachmentCaptureWorker(IServiceScopeFactory scopes, ILogger<TeamsAttachmentCaptureWorker> logger) : BackgroundService {
    static readonly SemaphoreSlim wake = new(0, 1);
    long reconcileCursor;

    /// <summary>Wakes the reader after an observation transaction has committed.</summary>
    internal static void Wake() {
        if (wake.CurrentCount == 0)
            try { wake.Release(); } catch (SemaphoreFullException) { }
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken) {
        while (!stoppingToken.IsCancellationRequested) {
            string stage = "scope";
            try {
                using IServiceScope scope = scopes.CreateScope();
                TeamsAttachmentCaptureService captures = scope.ServiceProvider.GetRequiredService<TeamsAttachmentCaptureService>();
                stage = "file-transfer";
                ITeamsFileTransferService files = scope.ServiceProvider.GetRequiredService<ITeamsFileTransferService>();
                if (await files.ProcessFileTransferAsync(stoppingToken)) continue;
                stage = "reconcile";
                await captures.ReconcileAsync(stoppingToken);
                stage = "cleanup";
                ITeamsRetentionService retention = scope.ServiceProvider.GetRequiredService<ITeamsRetentionService>();
                reconcileCursor = await retention.ReconcileDeletedMessagesAsync(reconcileCursor);
                await retention.CleanupAttachmentsAsync();
                stage = "capture";
                if (await captures.CaptureNextAsync(stoppingToken)) continue;
            } catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception exception) {
                Exception[] causes = TeamsFailureDiagnostics.FailureCauses(exception).ToArray();
                if (causes.Any(TeamsFailureDiagnostics.QuotesInput))
                    logger.LogError("Teams attachment capture failure stage={Stage} exceptions={ExceptionDetails}; durable work remains pending.",
                        stage, string.Join("\n", causes.Select(TeamsFailureDiagnostics.MessageFreeStack)));
                else
                    logger.LogError(exception, "Teams attachment capture failure stage={Stage}; durable work remains pending.", stage);
            }
            try { await wake.WaitAsync(TimeSpan.FromSeconds(1), stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }
}
