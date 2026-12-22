using Backend.Models.Messages;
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

        List<Backend.Models.Slack.SlackInbound> records = await fixture.RecordsAsync();
        Assert.That(records, Has.Count.EqualTo(2));
        Assert.That(records[0].ExpiresAt, Is.InRange(before + ThirtyDays, DateTimeOffset.UtcNow.ToUnixTimeSeconds() + ThirtyDays));
        Assert.That(records[1].ExpiresAt, Is.Null);
        Assert.That(cursor, Is.EqualTo(records[1].MessageId));
        Assert.That(wrapped, Is.Zero);
        await fixture.Database.Entities.Update<Backend.Models.Slack.SlackInbound>().Set(row => row.ExpiresAt == before - 1)
            .Where(row => row.MessageId == deleted).ExecuteAsync();

        await retention.CleanupAsync();

        Assert.That((await fixture.RecordsAsync()).Select(record => record.MessageId), Is.EqualTo(new[] { records[1].MessageId }));
    }

    [Test, Parallelizable]
    [Description("The background worker starts the expiry without being asked.")]
    public async Task StartAsync_DeletedMessage_SetsTheExpiry() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        await fixture.PostEventAsync(fixture.Message());
        long deleted = (await fixture.RecordsAsync()).Single().MessageId;
        await fixture.Database.Entities.Delete<Message>().Where(message => message.Id == deleted).ExecuteAsync();
        using SlackRetentionWorker worker = new(fixture.Services.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<SlackRetentionWorker>.Instance);

        await worker.StartAsync(CancellationToken.None);

        Assert.That(async () => (await fixture.RecordsAsync()).Single().ExpiresAt, Is.Not.Null.After(5000, 50));
        await worker.StopAsync(CancellationToken.None);
    }
}
