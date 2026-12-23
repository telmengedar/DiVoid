using Backend.Models.Messages;
using Backend.Models.Slack;
using Backend.Services.Slack;
using Backend.tests.Fixtures;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backend.tests.Tests;

/// <summary>How long a Slack record outlives its inbox message.</summary>
[TestFixture, Parallelizable]
public sealed class SlackRetentionTests {
    const long ThirtyDays = 30 * 24 * 60 * 60;

    [Test, Parallelizable]
    [Description("Only the record of a deleted inbox message gets an expiry, 30 days ahead, and is removed once that passed.")]
    public async Task ReconcileDeletedMessagesAsync_DeletedMessage_ExpiresItsRecordAfterThirtyDays([Values(false, true)] bool postgres) {
        using SlackFixture fixture = await SlackFixture.CreateAsync(postgres);
        await fixture.PostEventAsync(fixture.Message());
        await fixture.PostEventAsync(fixture.Message());
        long deleted = (await fixture.RecordsAsync())[0].MessageId;
        await fixture.Database.Entities.Delete<Message>().Where(message => message.Id == deleted).ExecuteAsync();
        using IServiceScope scope = fixture.Services.CreateScope();
        ISlackRetentionService retention = scope.ServiceProvider.GetRequiredService<ISlackRetentionService>();
        long before = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        long cursor = await retention.ReconcileDeletedMessagesAsync(0);
        long wrapped = await retention.ReconcileDeletedMessagesAsync(cursor);
        await retention.CleanupAsync();

        List<SlackInbound> records = await fixture.RecordsAsync();
        Assert.That(records, Has.Count.EqualTo(2));
        Assert.That(records[0].ExpiresAt, Is.InRange(before + ThirtyDays, DateTimeOffset.UtcNow.ToUnixTimeSeconds() + ThirtyDays));
        Assert.That(records[1].ExpiresAt, Is.Null);
        Assert.That(cursor, Is.EqualTo(records[1].MessageId));
        Assert.That(wrapped, Is.Zero);
        await fixture.Database.Entities.Update<SlackInbound>().Set(row => row.ExpiresAt == before - 1)
            .Where(row => row.MessageId == deleted).ExecuteAsync();

        await retention.CleanupAsync();

        Assert.That((await fixture.RecordsAsync()).Select(record => record.MessageId), Is.EqualTo(new[] { records[1].MessageId }));
    }

    [Test, Parallelizable]
    [Description("The send records live exactly as long as the record of the message they answer.")]
    public async Task CleanupAsync_ExpiredOrigin_RemovesItsSends([Values(false, true)] bool postgres) {
        using SlackFixture fixture = await SlackFixture.CreateAsync(postgres);
        long expired = await fixture.DeliverAsync(fixture.Message());
        long kept = await fixture.DeliverAsync(fixture.Message());
        foreach (long id in new[] { expired, kept })
            await fixture.Database.Entities.Insert<SlackDelivery>()
                .Columns(row => row.MessageId, row => row.CallerId, row => row.SendId)
                .Values(id, fixture.RecipientId, Guid.NewGuid().ToString("D")).ExecuteAsync();
        await fixture.Database.Entities.Update<SlackInbound>().Set(row => row.ExpiresAt == 1L)
            .Where(row => row.MessageId == expired).ExecuteAsync();
        using IServiceScope scope = fixture.Services.CreateScope();

        await scope.ServiceProvider.GetRequiredService<ISlackRetentionService>().CleanupAsync();

        Assert.That((await fixture.DeliveriesAsync()).Select(delivery => delivery.MessageId), Is.EqualTo(new[] { kept }));
        Assert.That((await fixture.RecordsAsync()).Select(record => record.MessageId), Is.EqualTo(new[] { kept }));
    }

    [Test, Parallelizable]
    [Description("The record of a send which answers no message outlives the retention pass, so its UUID never sends again.")]
    public async Task CleanupAsync_FreeSend_KeepsItsRecord([Values(false, true)] bool postgres) {
        using SlackFixture fixture = await SlackFixture.CreateAsync(postgres);
        long expired = await fixture.DeliverAsync(fixture.Message());
        foreach (long id in new[] { expired, 0L })
            await fixture.Database.Entities.Insert<SlackDelivery>()
                .Columns(row => row.MessageId, row => row.CallerId, row => row.SendId)
                .Values(id, fixture.RecipientId, Guid.NewGuid().ToString("D")).ExecuteAsync();
        await fixture.Database.Entities.Update<SlackInbound>().Set(row => row.ExpiresAt == 1L)
            .Where(row => row.MessageId == expired).ExecuteAsync();
        using IServiceScope scope = fixture.Services.CreateScope();

        await scope.ServiceProvider.GetRequiredService<ISlackRetentionService>().CleanupAsync();

        Assert.That((await fixture.DeliveriesAsync()).Select(delivery => delivery.MessageId), Is.EqualTo(new[] { 0L }));
    }

    [Test, Parallelizable]
    [Description("The background worker starts the expiry without being asked.")]
    public async Task StartAsync_DeletedMessage_SetsTheExpiry() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        await fixture.PostEventAsync(fixture.Message());
        long deleted = (await fixture.RecordsAsync()).Single().MessageId;
        await fixture.Database.Entities.Delete<Message>().Where(message => message.Id == deleted).ExecuteAsync();
        using SlackRetentionWorker worker = new(fixture.Services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System,
            NullLogger<SlackRetentionWorker>.Instance);

        await worker.StartAsync(CancellationToken.None);

        Assert.That(async () => (await fixture.RecordsAsync()).Single().ExpiresAt, Is.Not.Null.After(5000, 50));
        await worker.StopAsync(CancellationToken.None);
    }

    [Test, Parallelizable]
    [Description("The next pass of the worker continues behind the batch of the previous one.")]
    public async Task StartAsync_MoreRecordsThanOneBatch_ReachesTheLaterOnesOnTheNextPass() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        for (long id = 1; id <= 65; ++id) {
            if (id <= 64)
                await fixture.Database.Entities.Insert<Message>()
                    .Columns(message => message.AuthorId, message => message.RecipientId, message => message.Subject, message => message.Body,
                        message => message.CreatedAt)
                    .Values(0, fixture.RecipientId, "kept", "kept", DateTime.UtcNow).ExecuteAsync();
            await fixture.Database.Entities.Insert<SlackInbound>()
                .Columns(row => row.MessageId, row => row.RecipientId, row => row.EventKey)
                .Values(id, fixture.RecipientId, "key-" + id).ExecuteAsync();
        }
        SlackTickingClock clock = new();
        using SlackRetentionWorker worker = new(fixture.Services.GetRequiredService<IServiceScopeFactory>(), clock,
            NullLogger<SlackRetentionWorker>.Instance);
        await worker.StartAsync(CancellationToken.None);
        await clock.TimerCreated.WaitAsync(TimeSpan.FromSeconds(5));

        clock.Tick();

        Assert.That(async () => (await fixture.RecordsAsync()).Where(record => record.ExpiresAt != null).Select(record => record.MessageId),
            Is.EqualTo(new long[] { 65 }).After(5000, 50));
        await worker.StopAsync(CancellationToken.None);
    }
}
