namespace Backend.Services.Slack;

/// <summary>Runs the Slack retention in the background.</summary>
/// <param name="scopes">The application service scopes.</param>
/// <param name="clock">The source of the interval timer.</param>
/// <param name="logger">The worker failure logger.</param>
public sealed class SlackRetentionWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<SlackRetentionWorker> logger) : BackgroundService {
    static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken) {
        long cursor = 0;
        using PeriodicTimer timer = new(Interval, clock);
        do {
            try {
                using IServiceScope scope = scopes.CreateScope();
                ISlackRetentionService retention = scope.ServiceProvider.GetRequiredService<ISlackRetentionService>();
                cursor = await retention.ReconcileDeletedMessagesAsync(cursor);
                await retention.CleanupAsync();
            } catch (Exception exception) {
                logger.LogError(exception, "event=slack.retention.failed");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
