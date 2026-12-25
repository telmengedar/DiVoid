using Npgsql;
using Pooshit.Json;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Info;

namespace Backend.Services.ChangeStreams;

/// <summary>Feeds the changes committed by every process on the PostgreSQL database to the hub of this process.</summary>
/// <param name="database">The application database.</param>
/// <param name="hub">The hub serving the change streams.</param>
/// <param name="logger">Access to logging.</param>
public sealed class ChangeListener(IEntityManager database, ChangeHub hub, ILogger<ChangeListener> logger) : IHostedService {
    readonly IEntityManager database = database;
    readonly ChangeHub hub = hub;
    readonly ILogger<ChangeListener> logger = logger;
    readonly CancellationTokenSource stopping = new();
    readonly TaskCompletionSource attempted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    Task listening = Task.CompletedTask;

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken) {
        if (database.DBClient?.DBInfo is not PostgreInfo)
            return Task.CompletedTask;
        listening = ListenAsync();
        return attempted.Task.WaitAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken cancellationToken) {
        await stopping.CancelAsync();
        await listening;
    }

    async Task ListenAsync() {
        int failures = 0;
        while (!stopping.IsCancellationRequested) {
            try {
                await using NpgsqlConnection connection = await PostgresChangeChannel.ListenAsync(database, Receive, stopping.Token);
                hub.Resume();
                failures = 0;
                logger.LogInformation("event=changes.listener.connected");
                attempted.TrySetResult();
                while (true)
                    await connection.WaitAsync(stopping.Token);
            } catch (Exception exception) {
                hub.Suspend();
                attempted.TrySetResult();
                if (stopping.IsCancellationRequested)
                    return;
                logger.LogWarning(exception, "event=changes.listener.lost");
                await Task.WhenAny(Task.Delay(TimeSpan.FromSeconds(1 << failures), stopping.Token));
                failures = Math.Min(failures + 1, 4);
            }
        }
    }

    void Receive(string payload) {
        ChangeRecord change;
        try {
            change = Json.Read<ChangeRecord>(payload) ?? throw new FormatException("The payload holds no change.");
        } catch (Exception exception) {
            logger.LogWarning(exception, "event=changes.record.unreadable");
            hub.Reset();
            return;
        }
        hub.Publish([change]);
    }
}
