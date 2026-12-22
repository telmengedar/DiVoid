using Backend.Models.Slack;
using Backend.Services.Messages;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Entities.Operations;
using Pooshit.Ocelot.Fields;

namespace Backend.Services.Slack;

/// <inheritdoc />
public sealed class SlackRetentionService : ISlackRetentionService {
    const long RetentionSeconds = 30 * 24 * 60 * 60;
    readonly IEntityManager database;
    readonly IMessageService messages;

    /// <summary>Creates the Slack retention.</summary>
    /// <param name="database">The application database.</param>
    /// <param name="messages">The inbox existence query.</param>
    public SlackRetentionService(IEntityManager database, IMessageService messages) {
        this.database = database;
        this.messages = messages;
    }

    /// <inheritdoc />
    public async Task CleanupAsync() {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        LoadOperation<SlackInbound> expired = database.Load<SlackInbound>(row => row.MessageId)
            .Where(row => row.ExpiresAt != null && row.ExpiresAt <= now);
        await database.Delete<SlackDelivery>().Where(row => row.MessageId.In(expired)).ExecuteAsync();
        await database.Delete<SlackInbound>().Where(row => row.ExpiresAt != null && row.ExpiresAt <= now).ExecuteAsync();
    }

    /// <inheritdoc />
    public async Task<long> ReconcileDeletedMessagesAsync(long after) {
        List<long> batch = new();
        await foreach (SlackInbound row in database.Load<SlackInbound>(row => row.MessageId)
            .Where(row => row.ExpiresAt == null && row.MessageId > after).OrderBy(row => row.MessageId).Limit(64).ExecuteEntitiesAsync())
            batch.Add(row.MessageId);
        if (batch.Count == 0)
            return 0;
        long[] missing = batch.Except(await messages.ExistingIds(batch.ToArray())).ToArray();
        if (missing.Length > 0) {
            long? expires = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + RetentionSeconds;
            await database.Update<SlackInbound>()
                .Set(row => row.ExpiresAt == expires)
                .Where(row => row.MessageId.In(missing) && row.ExpiresAt == null).ExecuteAsync();
        }
        return batch[^1];
    }
}
