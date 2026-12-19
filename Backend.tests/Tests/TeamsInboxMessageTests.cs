using System.Net;
using Backend.Models.Messages;
using Backend.Models.Teams;
using Backend.Services.Teams;
using Backend.tests.Fixtures;
using Microsoft.Extensions.DependencyInjection;
using Pooshit.AspNetCore.Services.Data;
using Pooshit.Http;
using Pooshit.Http.Paths;
using Pooshit.Json;
using Pooshit.Ocelot.Tokens;

namespace Backend.tests.Tests;

/// <summary>Checks the Teams inbox record written beside each delivered inbox message, its read route and its retention.</summary>
[TestFixture, Parallelizable]
public class TeamsInboxMessageTests {
    static async Task<long> Receive(TeamsRoutingFixture fixture, string activityId) {
        Dictionary<string, object?> activity = TeamsWebhookFixture.Activity();
        activity["id"] = activityId;
        activity["from"] = new Dictionary<string, object> { ["id"] = "sender-1", ["name"] = "Toni" };
        using HttpResponseMessage response = await fixture.Host.Post(fixture.Host.Token(), activity);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
        return (await fixture.Database.Entities.Load<TeamsMessageOrigin>().Where(origin => origin.ActivityId == activityId).ExecuteEntityAsync()).MessageId;
    }

    static Task<HttpResponseMessage> List(TeamsRoutingFixture fixture, long caller, IEnumerable<long> messageIds) {
        string path = messageIds.Any()
            ? Rest.PathQuery(new QueryParameters("messageId", string.Join(",", messageIds)), "api/teams/inbox-messages")
            : Rest.Path("api/teams/inbox-messages");
        return fixture.Host.Send(HttpMethod.Get, path, fixture.UserToken(caller));
    }

    static async Task<TeamsInboxMessageDetails[]> Read(TeamsRoutingFixture fixture, long caller, params long[] messageIds) {
        using HttpResponseMessage response = await List(fixture, caller, messageIds);
        string body = await response.Content.ReadAsStringAsync();
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), body);
        return Json.Read<Page<TeamsInboxMessageDetails>>(body).Result;
    }

    static Task<TeamsInboxMessage> Record(TeamsRoutingDatabase database, long messageId) =>
        database.Entities.Load<TeamsInboxMessage>().Where(row => row.MessageId == messageId).ExecuteEntityAsync();

    static async Task<long> Count<T>(TeamsRoutingDatabase database) => await database.Entities.Load<T>(DB.Count()).ExecuteScalarAsync<long>();

    static Task SeedOrigin(TeamsRoutingDatabase database, long messageId) => database.Entities.Insert<TeamsMessageOrigin>()
        .Columns(origin => origin.MessageId, origin => origin.DedupKey, origin => origin.BotAppId, origin => origin.TenantId,
            origin => origin.RecipientId, origin => origin.ServiceUrl, origin => origin.ConversationId, origin => origin.ActivityId,
            origin => origin.BotId, origin => origin.SenderId, origin => origin.ReplyState)
        .Values(messageId, messageId.ToString("X64"), TeamsWebhookFixture.ClientId, TeamsWebhookFixture.TenantId, database.RecipientId,
            TeamsWebhookFixture.ServiceUrl, "seeded-conversation", "seeded-activity-" + messageId, "bot", "sender", TeamsReplyState.Pending).ExecuteAsync();

    static Task SeedRecord(TeamsRoutingDatabase database, long messageId) => database.Entities.Insert<TeamsInboxMessage>()
        .Columns(row => row.MessageId, row => row.RecipientId).Values(messageId, database.RecipientId).ExecuteAsync();

    static string RejectInserts(TeamsRoutingDatabase database, bool postgres, string table) {
        if (postgres) {
            database.Entities.DBClient.NonQuery("CREATE FUNCTION rejectrow() RETURNS trigger AS $$ BEGIN RAISE EXCEPTION 'rejected'; END $$ LANGUAGE plpgsql");
            database.Entities.DBClient.NonQuery($"CREATE TRIGGER rejectrow BEFORE INSERT ON {table} FOR EACH ROW EXECUTE FUNCTION rejectrow()");
            return $"DROP TRIGGER rejectrow ON {table}";
        }
        database.Entities.DBClient.NonQuery($"CREATE TRIGGER rejectrow BEFORE INSERT ON {table} BEGIN SELECT RAISE(ABORT, 'rejected'); END");
        return "DROP TRIGGER rejectrow";
    }

    static Task<TeamsMessageOrigin> Origin(TeamsRoutingDatabase database, long messageId) =>
        database.Entities.Load<TeamsMessageOrigin>().Where(row => row.MessageId == messageId).ExecuteEntityAsync();

    static Task<TeamsActivityObservation> Observation(TeamsRoutingDatabase database, long messageId) =>
        database.Entities.Load<TeamsActivityObservation>().Where(row => row.MessageId == messageId).ExecuteEntityAsync();

    /// <summary>Checks a Teams message and a Teams event each get an inbox record equal to the still-written message columns.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task ReceiveAsync_MessageAndEvent_WritesInboxRecordBesideMessageColumns() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        await Receive(fixture, "activity-1");
        Dictionary<string, object?> reaction = TeamsWebhookFixture.Activity();
        reaction["type"] = "messageReaction";
        reaction["reactionsAdded"] = new[] { new Dictionary<string, object> { ["type"] = "like" } };
        using HttpResponseMessage observed = await fixture.Host.Post(fixture.Host.Token(), reaction);
        Assert.That(observed.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        List<Message> messages = new();
        await foreach (Message message in database.Entities.Load<Message>().ExecuteEntitiesAsync())
            messages.Add(message);

        Assert.That(messages, Has.Count.EqualTo(2));
        Assert.That(messages.Select(message => message.Subject), Is.EquivalentTo(new[] { "[divoid] Teams message", "[divoid] Teams event" }));
        foreach (Message message in messages) {
            TeamsInboxMessage record = await Record(database, message.Id);
            Assert.Multiple(() => {
                Assert.That(message.ReplyTransport, Is.EqualTo("teams"));
                Assert.That(message.TeamsMetadata, Is.Not.Null);
                Assert.That(record.RecipientId, Is.EqualTo(message.RecipientId));
                Assert.That(record.ExternalAuthorDisplayName, Is.EqualTo(message.ExternalAuthorDisplayName));
                Assert.That(record.Metadata, Is.EqualTo(message.TeamsMetadata));
            });
        }
    }

    /// <summary>Checks a failing inbox record write rolls back the inbox message and the origin of the same ingest transaction.</summary>
    /// <param name="postgres">Whether PostgreSQL is selected.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase(false), TestCase(true), Parallelizable]
    public async Task ReceiveAsync_InboxRecordWriteFails_RollsBackInboxMessage(bool postgres) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(postgres);
        using TeamsRoutingFixture fixture = new(database);
        string drop = RejectInserts(database, postgres, "teamsinboxmessage");

        using HttpResponseMessage failed = await fixture.Host.Post(fixture.Host.Token()).WaitAsync(TimeSpan.FromSeconds(20));

        Assert.That(failed.StatusCode, Is.EqualTo(HttpStatusCode.InternalServerError));
        Assert.That(await Count<Message>(database), Is.Zero);
        Assert.That(await Count<TeamsMessageOrigin>(database), Is.Zero);
        Assert.That(await Count<TeamsInboxMessage>(database), Is.Zero);
        database.Entities.DBClient.NonQuery(drop);
        long delivered = await Receive(fixture, "activity-1");
        Assert.That(await Count<Message>(database), Is.EqualTo(1));
        Assert.That(await Origin(database, delivered), Is.Not.Null);
    }

    /// <summary>Checks a failing origin write rolls back the inbox message and the inbox record of the same ingest transaction.</summary>
    /// <param name="postgres">Whether PostgreSQL is selected.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase(false), TestCase(true), Parallelizable]
    public async Task ReceiveAsync_OriginWriteFails_RollsBackInboxRecord(bool postgres) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(postgres);
        using TeamsRoutingFixture fixture = new(database);
        string drop = RejectInserts(database, postgres, "teamsmessageorigin");

        using HttpResponseMessage failed = await fixture.Host.Post(fixture.Host.Token()).WaitAsync(TimeSpan.FromSeconds(20));

        Assert.That(failed.StatusCode, Is.EqualTo(HttpStatusCode.InternalServerError));
        Assert.That(await Count<Message>(database), Is.Zero);
        Assert.That(await Count<TeamsMessageOrigin>(database), Is.Zero);
        Assert.That(await Count<TeamsInboxMessage>(database), Is.Zero);
        database.Entities.DBClient.NonQuery(drop);
        long delivered = await Receive(fixture, "activity-1");
        Assert.That(await Record(database, delivered), Is.Not.Null);
    }

    /// <summary>Checks the inbox record read returns the Teams metadata of a requested own message.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task ListInboxMessages_RequestedOwnMessage_ReturnsTeamsMetadata() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        long id = await Receive(fixture, "activity-1");

        TeamsInboxMessageDetails[] own = await Read(fixture, database.RecipientId, id, id + 1000);

        Assert.That(own, Has.Length.EqualTo(1));
        Assert.Multiple(() => {
            Assert.That(own[0].MessageId, Is.EqualTo(id));
            Assert.That(own[0].ExternalAuthorDisplayName, Is.EqualTo("Toni"));
            Assert.That(own[0].Teams.ConversationId, Is.EqualTo("conversation-1"));
            Assert.That(own[0].Teams.From.Id, Is.EqualTo("sender-1"));
        });
    }

    /// <summary>Checks the inbox record read returns no record of another recipient, also for an administrator.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task ListInboxMessages_OtherRecipientsMessageIds_ReturnsNoRecords() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        long id = await Receive(fixture, "activity-1");
        Assert.That((await Record(database, id)).RecipientId, Is.EqualTo(database.RecipientId));

        TeamsInboxMessageDetails[] foreign = await Read(fixture, database.OtherId, id);

        Assert.That(foreign, Is.Empty);
    }

    /// <summary>Checks the inbox record read omits an own record whose id was not requested.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task ListInboxMessages_OwnedRecordNotRequested_OmitsRecord() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        long requested = await Receive(fixture, "activity-1");
        long unrequested = await Receive(fixture, "activity-2");
        Assert.That((await Record(database, unrequested)).RecipientId, Is.EqualTo(database.RecipientId));

        TeamsInboxMessageDetails[] page = await Read(fixture, database.RecipientId, requested);

        Assert.That(page.Select(record => record.MessageId), Is.EqualTo(new[] { requested }));
    }

    /// <summary>Checks the inbox record read rejects a request without ids or with more ids than one inbox page.</summary>
    /// <param name="count">The number of requested ids.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase(0), TestCase(501), Parallelizable]
    public async Task ListInboxMessages_IdCountOutsideBounds_Returns400(int count) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);

        using HttpResponseMessage response = await List(fixture, database.RecipientId, Enumerable.Range(1, count).Select(index => (long)index));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
    }

    /// <summary>Checks the inbox record read rejects an id parameter that is present but empty.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task ListInboxMessages_EmptyIdParameter_Returns400() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);

        using HttpResponseMessage response = await fixture.Host.Send(HttpMethod.Get,
            Rest.PathQuery(new QueryParameters("messageId", ""), "api/teams/inbox-messages"), fixture.UserToken(database.RecipientId));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
    }

    /// <summary>Checks the inbox record read rejects an empty id array.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task ListInboxMessages_EmptyIdArray_ThrowsArgumentException() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        using IServiceScope scope = fixture.Host.Services.CreateScope();
        TeamsMessageService teams = scope.ServiceProvider.GetRequiredService<TeamsMessageService>();

        Assert.That(() => teams.ListInboxMessages(database.RecipientId, [], new ListFilter(), CancellationToken.None), Throws.ArgumentException);
    }

    /// <summary>Checks the inbox record read accepts exactly one inbox page of ids.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task ListInboxMessages_MaximumIdCount_ReturnsRecord() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        long id = await Receive(fixture, "activity-1");
        long[] ids = Enumerable.Range(1, 499).Select(index => id + index).Prepend(id).ToArray();
        Assert.That(ids, Has.Length.EqualTo(500));

        TeamsInboxMessageDetails[] page = await Read(fixture, database.RecipientId, ids);

        Assert.That(page.Select(record => record.MessageId), Is.EqualTo(new[] { id }));
    }

    /// <summary>Checks a reconcile step starts the window and removes the record of the deleted message only.</summary>
    /// <param name="postgres">Whether PostgreSQL is selected.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase(false), TestCase(true), Parallelizable]
    public async Task ReconcileDeletedMessagesAsync_MessageDeleted_SetsExpiryAndRemovesRecord(bool postgres) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(postgres);
        using TeamsRoutingFixture fixture = new(database);
        long deleted = await Receive(fixture, "activity-1");
        long kept = await Receive(fixture, "activity-2");
        using HttpResponseMessage delete = await fixture.Host.Send(HttpMethod.Delete, Rest.Path("api/messages", deleted), fixture.UserToken(database.RecipientId));
        Assert.That(delete.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await Count<Message>(database), Is.EqualTo(1));
        Assert.That((await Origin(database, deleted)).ExpiresAt, Is.Null);
        Assert.That((await Observation(database, deleted)).ExpiresAt, Is.Null);
        Assert.That(await Record(database, deleted), Is.Not.Null);
        long before = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        await fixture.ReconcileDeletedMessagesAsync();
        long after = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        TeamsMessageOrigin deletedOrigin = await Origin(database, deleted);
        TeamsActivityObservation deletedObservation = await Observation(database, deleted);
        TeamsInboxMessage deletedRecord = await Record(database, deleted);
        TeamsMessageOrigin keptOrigin = await Origin(database, kept);
        TeamsActivityObservation keptObservation = await Observation(database, kept);
        TeamsInboxMessage keptRecord = await Record(database, kept);
        Assert.Multiple(() => {
            Assert.That(deletedOrigin.ExpiresAt, Is.InRange(before + 30 * 24 * 60 * 60, after + 30 * 24 * 60 * 60));
            Assert.That(deletedObservation.ExpiresAt, Is.InRange(before + 30 * 24 * 60 * 60, after + 30 * 24 * 60 * 60));
            Assert.That(deletedRecord, Is.Null);
            Assert.That(keptOrigin.ExpiresAt, Is.Null);
            Assert.That(keptObservation.ExpiresAt, Is.Null);
            Assert.That(keptRecord, Is.Not.Null);
        });
    }

    /// <summary>Checks a sweep reconciles every deleted message when the candidate tables hold uneven id ranges.</summary>
    /// <param name="postgres">Whether PostgreSQL is selected.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase(false), TestCase(true), Parallelizable]
    public async Task ReconcileDeletedMessagesAsync_CandidatesUnevenAcrossTables_ReconcilesEveryDeletedMessage(bool postgres) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(postgres);
        using TeamsRoutingFixture fixture = new(database);
        foreach (long id in Enumerable.Range(1, 64).Append(120))
            await SeedOrigin(database, id);
        foreach (long id in Enumerable.Range(100, 65).Where(id => id != 120))
            await SeedRecord(database, id);
        Assert.That(await Count<Message>(database), Is.Zero);
        Assert.That(await Count<TeamsMessageOrigin>(database), Is.EqualTo(65));
        Assert.That(await Count<TeamsInboxMessage>(database), Is.EqualTo(64));

        await fixture.ReconcileDeletedMessagesAsync();

        Assert.That(await Count<TeamsInboxMessage>(database), Is.Zero);
        Assert.That(await database.Entities.Load<TeamsMessageOrigin>(DB.Count()).Where(origin => origin.ExpiresAt == null).ExecuteScalarAsync<long>(), Is.Zero);
    }

    /// <summary>Checks the capture worker reconciles a deleted message without any Teams request after the delete.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task ExecuteAsync_MessageDeletedWithoutTeamsRequest_ReconcilesRecord() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database, configureServices: services => services.AddHostedService<TeamsAttachmentCaptureWorker>());
        long deleted = await Receive(fixture, "activity-1");
        using HttpResponseMessage delete = await fixture.Host.Send(HttpMethod.Delete, Rest.Path("api/messages", deleted), fixture.UserToken(database.RecipientId));
        Assert.That(delete.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await Count<Message>(database), Is.Zero);

        using CancellationTokenSource budget = new(TimeSpan.FromSeconds(15));
        while ((await Origin(database, deleted)).ExpiresAt == null || await Record(database, deleted) != null)
            await Task.Delay(25, budget.Token);

        Assert.That((await Origin(database, deleted)).ExpiresAt, Is.Not.Null);
        Assert.That(await Record(database, deleted), Is.Null);
    }

    /// <summary>Checks the capture worker carries its cursor across steps and reaches a deleted message behind more than one batch of live messages.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task ExecuteAsync_DeletedMessageBehindLiveBatch_ReconcilesRecord() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database, configureServices: services => services.AddHostedService<TeamsAttachmentCaptureWorker>());
        long deleted = 0;
        for (int index = 0; index < 65; ++index)
            deleted = await Receive(fixture, "activity-" + index);
        using HttpResponseMessage delete = await fixture.Host.Send(HttpMethod.Delete, Rest.Path("api/messages", deleted), fixture.UserToken(database.RecipientId));
        Assert.That(delete.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await Count<Message>(database), Is.EqualTo(64));

        using CancellationTokenSource budget = new(TimeSpan.FromSeconds(30));
        while ((await Origin(database, deleted)).ExpiresAt == null || await Record(database, deleted) != null)
            await Task.Delay(25, budget.Token);

        Assert.That(await Count<TeamsInboxMessage>(database), Is.EqualTo(64));
    }

    /// <summary>Checks a reply status read starts no retention of another deleted message.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task GetAsync_AnotherMessageDeleted_StartsNoRetention() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        long deleted = await Receive(fixture, "activity-1");
        long kept = await Receive(fixture, "activity-2");
        using HttpResponseMessage delete = await fixture.Host.Send(HttpMethod.Delete, Rest.Path("api/messages", deleted), fixture.UserToken(database.RecipientId));
        Assert.That(delete.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await Count<Message>(database), Is.EqualTo(1));

        using HttpResponseMessage status = await fixture.Status(kept);

        Assert.That(status.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await Origin(database, deleted)).ExpiresAt, Is.Null);
        Assert.That(await Record(database, deleted), Is.Not.Null);
    }
}
