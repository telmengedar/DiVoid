using Backend.Models.Messages;
using Backend.Models.Teams;
using Backend.Services.Messages;
using Backend.Services.Transactions;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Fields;

namespace Backend.Services.Teams;

/// <inheritdoc />
public sealed class TeamsRetentionService : ITeamsRetentionService {
    readonly IEntityManager database;
    readonly UnitOfWorkRunner units;
    readonly IMessageService messages;

    /// <summary>Creates the Teams retention.</summary>
    /// <param name="database">The application database.</param>
    /// <param name="units">The unit-of-work runner.</param>
    /// <param name="messages">The inbox existence query.</param>
    public TeamsRetentionService(IEntityManager database, UnitOfWorkRunner units, IMessageService messages) {
        this.database = database;
        this.units = units;
        this.messages = messages;
    }

    /// <inheritdoc />
    public async Task CleanupAsync() {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        await CleanupAttachmentsAsync();
        List<long> ids = new();
        await foreach (TeamsMessageOrigin origin in database.Load<TeamsMessageOrigin>()
            .Where(route => route.ExpiresAt != null && route.ExpiresAt <= now).Limit(64).ExecuteEntitiesAsync())
            ids.Add(origin.MessageId);
        ids.Sort();
        if (ids.Count > 0)
            await units.RunAsync(async transaction => {
                foreach (long id in ids) {
                    long removed = await database.Delete<TeamsMessageOrigin>()
                        .Where(origin => origin.MessageId == id && origin.ExpiresAt != null && origin.ExpiresAt <= now).ExecuteAsync(transaction);
                    if (removed != 0)
                        await database.Delete<TeamsMessageReply>().Where(reply => reply.MessageId == id).ExecuteAsync(transaction);
                }
                return true;
            });
    }

    /// <inheritdoc />
    public async Task CleanupAttachmentsAsync() {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        List<long> ids = new();
        await foreach (TeamsActivityObservation parent in database.Load<TeamsActivityObservation>()
            .Where(row => row.ExpiresAt != null && row.ExpiresAt <= now).Limit(64).ExecuteEntitiesAsync()) ids.Add(parent.MessageId);
        foreach (long id in ids)
            await units.RunAsync(async transaction => {
                long removed = await database.Delete<TeamsActivityObservation>().Where(row => row.MessageId == id && row.ExpiresAt <= now).ExecuteAsync(transaction);
                if (removed == 1) {
                    await database.Delete<TeamsAttachmentChunk>().Where(row => row.MessageId == id).ExecuteAsync(transaction);
                    await database.Delete<TeamsAttachmentCapture>().Where(row => row.MessageId == id).ExecuteAsync(transaction);
                }
                return true;
            });
    }

    /// <inheritdoc />
    public async Task<long> ReconcileDeletedMessagesAsync(long after) {
        SortedSet<long> candidates = new();
        await foreach (TeamsMessageOrigin row in database.Load<TeamsMessageOrigin>(origin => origin.MessageId)
            .Where(origin => origin.ExpiresAt == null && origin.MessageId > after).OrderBy(origin => origin.MessageId).Limit(64).ExecuteEntitiesAsync())
            candidates.Add(row.MessageId);
        await foreach (TeamsActivityObservation row in database.Load<TeamsActivityObservation>(activity => activity.MessageId)
            .Where(activity => activity.ExpiresAt == null && activity.MessageId > after).OrderBy(activity => activity.MessageId).Limit(64).ExecuteEntitiesAsync())
            candidates.Add(row.MessageId);
        await foreach (TeamsInboxMessage row in database.Load<TeamsInboxMessage>(inbox => inbox.MessageId)
            .Where(inbox => inbox.MessageId > after).OrderBy(inbox => inbox.MessageId).Limit(64).ExecuteEntitiesAsync())
            candidates.Add(row.MessageId);
        if (candidates.Count == 0)
            return 0;
        long[] batch = candidates.Take(64).ToArray();
        long[] missing = batch.Except(await messages.ExistingIds(batch)).ToArray();
        if (missing.Length > 0) {
            long? expires = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 30 * 24 * 60 * 60;
            await database.Update<TeamsMessageOrigin>()
                .Set(origin => origin.ExpiresAt == expires)
                .Where(origin => origin.MessageId.In(missing) && origin.ExpiresAt == null).ExecuteAsync();
            await database.Update<TeamsActivityObservation>()
                .Set(activity => activity.ExpiresAt == expires)
                .Where(activity => activity.MessageId.In(missing) && activity.ExpiresAt == null).ExecuteAsync();
            await database.Delete<TeamsInboxMessage>().Where(inbox => inbox.MessageId.In(missing)).ExecuteAsync();
        }
        return batch[^1];
    }
}
