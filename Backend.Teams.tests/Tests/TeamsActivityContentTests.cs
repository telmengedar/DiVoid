using System.Net;
using System.Text;
using Backend.Models.Messages;
using Backend.Services.Teams;
using Backend.tests.Fixtures;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Teams.Apps;
using Microsoft.Teams.Apps.Schema;
using Microsoft.Teams.Core.Schema;
using Pooshit.Http.Paths;
using Pooshit.Json;
using Pooshit.Ocelot.Tokens;

namespace Backend.tests.Tests;

/// <summary>Qualifies retained untrusted activity content through signed native Startup ingress.</summary>
[TestFixture, Parallelizable]
public class TeamsActivityContentTests {
    static Task<HttpResponseMessage> Get(TeamsRoutingFixture fixture, long id, long? caller = null, string suffix = "activity") =>
        fixture.Host.Send(HttpMethod.Get, Rest.Path("api/messages", id, "teams", suffix), fixture.UserToken(caller ?? fixture.Database.RecipientId));

    static async Task<TeamsActivityDetails> Read(TeamsRoutingFixture fixture, long id) {
        using HttpResponseMessage response = await Get(fixture, id);
        string body = await response.Content.ReadAsStringAsync();
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), body);
        return Json.Read<TeamsActivityDetails>(body);
    }

    static async Task Post(TeamsRoutingFixture fixture, string wire, HttpStatusCode status = HttpStatusCode.OK) {
        using HttpResponseMessage response = await fixture.Host.PostBody(fixture.Host.Token(), new StringContent(wire, Encoding.UTF8, "application/json"));
        Assert.That(response.StatusCode, Is.EqualTo(status), await response.Content.ReadAsStringAsync());
    }

    /// <summary>Checks exact private capture, readable emote position and whole supplied safe content.</summary>
    /// <returns>The asynchronous qualification.</returns>
    [Test, Parallelizable]
    public async Task RichOnlyActivity_PreservesRawEmojiUnknownFieldsAndNativeIndex() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        Dictionary<string, object?> activity = TeamsWebhookFixture.Activity();
        activity.Remove("text");
        activity["attachments"] = new object[] {
            new Dictionary<string, object> { ["contentType"] = "text/html", ["content"] = "<div>vor<img src='https://private.invalid/emote?token=hidden' alt='😂' />nach<at>Max</at></div>" },
            new Dictionary<string, object> { ["name"] = "ready.zip", ["contentType"] = "application/vnd.microsoft.teams.file.download.info", ["contentUrl"] = "https://private.invalid/tile",
                ["content"] = new Dictionary<string, object> { ["downloadUrl"] = "https://private.invalid/file?token=hidden", ["uniqueId"] = "opaque-file", ["fileType"] = "zip" } }
        };
        activity["providerExtension"] = new Dictionary<string, object> { ["future"] = new object[] { 1, "unfiltered ✓", true } };
        string wire = "  " + Json.WriteString(activity) + "\n";
        await Post(fixture, wire);
        Message inbox = await database.Entities.Load<Message>().ExecuteEntityAsync();
        TeamsActivityObservation retained = await database.Entities.Load<TeamsActivityObservation>().ExecuteEntityAsync();
        Assert.Multiple(() => {
            Assert.That(retained.RawActivity, Is.EqualTo(Encoding.UTF8.GetBytes(wire)));
            Assert.That(inbox.Body, Does.Contain("vor😂nachMax"));
            Assert.That(inbox.Body, Does.Not.Contain("hidden"));
        });
        TeamsActivityDetails view = await Read(fixture, inbox.Id);
        string content = Json.WriteString(view.Activity);
        Assert.Multiple(() => {
            Assert.That(view.Availability, Is.EqualTo("captured"));
            Assert.That(view.Replyable, Is.True);
            Assert.That(view.Attachments.Select(item => item.Index), Is.EqualTo(new[] { 0, 1 }));
            Assert.That(view.Attachments[1].Name, Is.EqualTo("ready.zip"));
            Assert.That(view.Attachments.All(item => item.Availability == "unavailable"), Is.True);
            Assert.That(content, Does.Contain("unfiltered ✓").And.Contain("opaque-file").And.Contain("alt='😂'"));
            Assert.That(content, Does.Not.Contain(TeamsWebhookFixture.ServiceUrl).And.Not.Contain("private.invalid").And.Not.Contain("hidden"));
            Assert.That(view.Omissions.Select(item => item.Path), Does.Contain("/serviceUrl").And.Contain("/attachments/1/content/downloadUrl"));
        });
        using HttpResponseMessage descriptor = await Get(fixture, inbox.Id, suffix: "attachments/1");
        Assert.That(descriptor.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(Json.Read<TeamsAttachmentMetadata>(await descriptor.Content.ReadAsStringAsync()).Index, Is.EqualTo(1));
        Assert.That(fixture.Host.Connector.Methods, Is.Empty);
    }

    /// <summary>Checks file-only messages survive consumption under original-recipient expiry checks.</summary>
    /// <returns>The asynchronous qualification.</returns>
    [Test, Parallelizable]
    public async Task AttachmentOnlyActivity_AfterConsumptionKeepsPrivateContentAndDeniesOthers() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        Dictionary<string, object?> activity = TeamsWebhookFixture.Activity();
        activity.Remove("text");
        activity["attachments"] = new[] { new Dictionary<string, object> { ["contentType"] = "image/*" } };
        await Post(fixture, Json.WriteString(activity));
        Message inbox = await database.Entities.Load<Message>().ExecuteEntityAsync();
        Assert.That(inbox, Is.Not.Null);
        Assert.That(await database.Entities.Load<TeamsMessageOrigin>(DB.Count()).ExecuteScalarAsync<long>(), Is.EqualTo(1));
        using HttpResponseMessage other = await Get(fixture, inbox.Id, database.OtherId);
        Assert.That(other.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        using HttpResponseMessage deleted = await fixture.Host.Send(HttpMethod.Delete, Rest.Path("api/messages", inbox.Id), fixture.UserToken(database.RecipientId));
        Assert.That(deleted.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        long swept = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        await fixture.ReconcileDeletedMessagesAsync();
        Assert.That((await Read(fixture, inbox.Id)).Attachments.Single().ContentType, Is.EqualTo("image/*"));
        TeamsActivityObservation retained = await database.Entities.Load<TeamsActivityObservation>().ExecuteEntityAsync();
        Assert.That(retained.ExpiresAt, Is.InRange(swept + 30 * 24 * 60 * 60, DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 30 * 24 * 60 * 60));
        await database.Entities.Update<TeamsActivityObservation>().Set(row => row.ExpiresAt == 1L).Where(row => row.MessageId == inbox.Id).ExecuteAsync();
        await database.Entities.Update<TeamsMessageOrigin>().Set(row => row.ExpiresAt == 1L).Where(row => row.MessageId == inbox.Id).ExecuteAsync();
        using HttpResponseMessage expired = await Get(fixture, inbox.Id);
        Assert.That(expired.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(await database.Entities.Load<TeamsActivityObservation>(DB.Count()).ExecuteScalarAsync<long>(), Is.Zero);
        Assert.That(fixture.Host.Connector.Methods, Is.Empty);
    }

    /// <summary>Checks an exact replay resolves to the first message and leaves its observation as stored.</summary>
    /// <returns>The asynchronous qualification.</returns>
    [Test, Parallelizable]
    public async Task ReceiveAsync_ReplayedActivity_ReturnsOriginalIdWithoutTelemetry() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        string wire = Json.WriteString(TeamsWebhookFixture.Activity());
        MessageActivity activity = (MessageActivity)TeamsActivity.FromActivity(CoreActivity.FromJsonString(wire));
        ITeamsIngestService messages = fixture.Host.Services.GetRequiredService<ITeamsIngestService>();
        long first = await messages.ReceiveAsync(activity, default, Encoding.UTF8.GetBytes(wire));
        await database.Entities.Update<TeamsActivityObservation>().Set(row => row.ObservedAt == 1L).ExecuteAsync();
        string stored = Json.WriteString(await database.Entities.Load<TeamsActivityObservation>().ExecuteEntityAsync());

        long replayed = await messages.ReceiveAsync(activity, default, Encoding.UTF8.GetBytes(wire));

        Assert.That(first, Is.GreaterThan(0));
        Assert.That(replayed, Is.EqualTo(first));
        Assert.That(await database.Entities.Load<Message>(DB.Count()).ExecuteScalarAsync<long>(), Is.EqualTo(1));
        Assert.That(Json.WriteString(await database.Entities.Load<TeamsActivityObservation>().ExecuteEntityAsync()), Is.EqualTo(stored));
        using HttpResponseMessage response = await Get(fixture, first);
        string details = await response.Content.ReadAsStringAsync();
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), details);
        Assert.That(details, Does.Contain("\"observedAt\""));
        Assert.That(details, Does.Not.Contain("\"receiptCount\"").And.Not.Contain("\"lastReceivedAt\""));
    }

    /// <summary>Checks the server receipt time is stored and returned unchanged by the details view.</summary>
    /// <returns>The asynchronous qualification.</returns>
    [Test, Parallelizable]
    public async Task ReceiveAsync_FirstDelivery_RecordsReceiptTime() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        long before = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        await Post(fixture, Json.WriteString(TeamsWebhookFixture.Activity()));

        TeamsActivityObservation stored = await database.Entities.Load<TeamsActivityObservation>().ExecuteEntityAsync();
        Assert.That(stored.ObservedAt, Is.InRange(before, DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
        Assert.That((await Read(fixture, stored.MessageId)).ObservedAt, Is.EqualTo(stored.ObservedAt));
    }

    /// <summary>Checks exact delivery dedup and distinct native update, delete, reaction and unknown observations.</summary>
    /// <param name="type">The delivered event type.</param>
    /// <returns>The asynchronous qualification.</returns>
    [TestCase("messageUpdate"), TestCase("messageDelete"), TestCase("messageReaction"), TestCase("futureActivity"), Parallelizable]
    public async Task EventWithOriginalId_PreservesFirstMessageAndHasNoReplyAuthority(string type) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        Dictionary<string, object?> activity = TeamsWebhookFixture.Activity();
        string firstWire = Json.WriteString(activity);
        await Post(fixture, firstWire);
        Message original = await database.Entities.Load<Message>().ExecuteEntityAsync();
        await Post(fixture, firstWire);
        Assert.That(await database.Entities.Load<Message>(DB.Count()).ExecuteScalarAsync<long>(), Is.EqualTo(1));
        Assert.That(await database.Entities.Load<TeamsActivityObservation>(DB.Count()).ExecuteScalarAsync<long>(), Is.EqualTo(1));
        activity["type"] = type;
        activity["text"] = "updated content";
        activity["reactionsAdded"] = new[] { new Dictionary<string, object> { ["type"] = "like" } };
        string eventWire = Json.WriteString(activity);
        await Post(fixture, eventWire);
        await Post(fixture, eventWire);
        Assert.That(await database.Entities.Load<Message>(DB.Count()).ExecuteScalarAsync<long>(), Is.EqualTo(2));
        Assert.That(await database.Entities.Load<TeamsActivityObservation>(DB.Count()).ExecuteScalarAsync<long>(), Is.EqualTo(2));
        Message eventInbox = await database.Entities.Load<Message>().Where(row => row.Id != original.Id).ExecuteEntityAsync();
        Assert.That(eventInbox.Body, Does.Contain(type));
        TeamsActivityDetails observation = await Read(fixture, eventInbox.Id);
        Assert.Multiple(() => {
            Assert.That(observation.ActivityType, Is.EqualTo(type));
            Assert.That(observation.Replyable, Is.False);
            Assert.That(observation.Activity["text"], Is.EqualTo("updated content"));
        });
        Assert.That(await database.Entities.Load<TeamsMessageOrigin>(DB.Count()).ExecuteScalarAsync<long>(), Is.EqualTo(1));
        Assert.That((await database.Entities.Load<Message>().Where(row => row.Id == original.Id).ExecuteEntityAsync()).Body, Is.EqualTo(original.Body));
        using HttpResponseMessage noReply = await fixture.Status(eventInbox.Id);
        Assert.That(noReply.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(fixture.Host.Connector.Methods, Is.Empty);
    }

    /// <summary>Checks unsupported invokes are retained without executing their supplied values.</summary>
    /// <returns>The asynchronous qualification.</returns>
    [Test, Parallelizable]
    public async Task ControlWithoutMessageIds_RetainsExplicitUnsupportedOutcomeAndPrivateOmissions() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        Dictionary<string, object?> activity = TeamsWebhookFixture.Activity();
        activity["type"] = "invoke";
        activity["name"] = "opaque/control";
        activity.Remove("id");
        activity.Remove("from");
        activity.Remove("conversation");
        activity.Remove("recipient");
        activity["value"] = new Dictionary<string, object> { ["action"] = "accept", ["accessToken"] = "private-proof", ["uploadInfo"] = new Dictionary<string, object> { ["uploadUrl"] = "https://private.invalid/upload" } };
        await Post(fixture, Json.WriteString(activity), HttpStatusCode.NotImplemented);
        Message inbox = await database.Entities.Load<Message>().ExecuteEntityAsync();
        Assert.That(inbox.Body, Does.Contain("invoke/opaque/control").And.Contain("501"));
        Assert.That(inbox.Body, Does.Not.Contain("private-proof").And.Not.Contain("private.invalid"));
        TeamsActivityDetails view = await Read(fixture, inbox.Id);
        Assert.That(view.Protocol.Status, Is.EqualTo(501));
        Assert.That(view.Replyable, Is.False);
        Assert.That(await database.Entities.Load<TeamsMessageOrigin>(DB.Count()).ExecuteScalarAsync<long>(), Is.Zero);
        Assert.That(fixture.Host.Connector.Methods, Is.Empty);
    }

    /// <summary>Checks changed message redelivery is preserved without rewriting the original snapshot.</summary>
    /// <returns>The asynchronous qualification.</returns>
    [Test, Parallelizable]
    public async Task ChangedMessageRedelivery_IsSeparateNonreplyableVariant() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        Dictionary<string, object?> activity = TeamsWebhookFixture.Activity();
        await Post(fixture, Json.WriteString(activity));
        Message original = await database.Entities.Load<Message>().ExecuteEntityAsync();
        activity["text"] = "changed delivered bytes";
        await Post(fixture, Json.WriteString(activity));
        Message variant = await database.Entities.Load<Message>().Where(row => row.Id != original.Id).ExecuteEntityAsync();
        TeamsActivityDetails view = await Read(fixture, variant.Id);
        Assert.That(view.OriginalMessageId, Is.EqualTo(original.Id));
        Assert.That(view.Replyable, Is.False);
        Assert.That(variant.Body, Does.Contain("message redelivery variant"));
        Assert.That((await Read(fixture, original.Id)).Activity["text"], Is.Not.EqualTo(activity["text"]));
    }
    /// <summary>Checks exact event replays preserve consumed expiry and the original recipient across rebind.</summary>
    /// <returns>The asynchronous qualification.</returns>
    [Test, Parallelizable]
    public async Task ConsumedEvent_ExactReplayDoesNotReviveInboxTransferRecipientOrExtendExpiry() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        Dictionary<string, object?> activity = TeamsWebhookFixture.Activity();
        activity["type"] = "typing";
        activity.Remove("id");
        string wire = Json.WriteString(activity);
        await Post(fixture, wire);
        Message inbox = await database.Entities.Load<Message>().ExecuteEntityAsync();
        using HttpResponseMessage deleted = await fixture.Host.Send(HttpMethod.Delete, Rest.Path("api/messages", inbox.Id), fixture.UserToken(database.RecipientId));
        Assert.That(deleted.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        await fixture.ReconcileDeletedMessagesAsync();
        await Read(fixture, inbox.Id);
        TeamsActivityObservation before = await database.Entities.Load<TeamsActivityObservation>().ExecuteEntityAsync();
        Assert.That(before.ExpiresAt, Is.Not.Null);
        await database.SetBindingAsync(database.BindingId, database.RecipientId, database.OtherId, "rebound");
        await Post(fixture, wire);
        TeamsActivityDetails read = await Read(fixture, inbox.Id);
        Assert.Multiple(() => {
            Assert.That(read.ExpiresAt, Is.EqualTo(before.ExpiresAt));
            Assert.That(read.NativeActivityId, Is.Null);
            Assert.That(read.Replyable, Is.False);
        });
        using HttpResponseMessage other = await Get(fixture, inbox.Id, database.OtherId);
        Assert.That(other.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(await database.Entities.Load<TeamsActivityObservation>(DB.Count()).ExecuteScalarAsync<long>(), Is.EqualTo(1));
        Assert.That(await database.Entities.Load<Message>(DB.Count()).ExecuteScalarAsync<long>(), Is.Zero);
        Assert.That(await database.Entities.Load<TeamsMessageOrigin>(DB.Count()).ExecuteScalarAsync<long>(), Is.Zero);
    }

    /// <summary>Checks absent message-only identifiers produce a retained nonreplyable event.</summary>
    /// <param name="missing">The absent native message field.</param>
    /// <returns>The asynchronous qualification.</returns>
    [TestCase("id"), TestCase("conversation"), TestCase("from"), TestCase("recipient"), Parallelizable]
    public async Task MessageWithoutReplyPrerequisites_IsPreservedWithoutOrigin(string missing) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        Dictionary<string, object?> activity = TeamsWebhookFixture.Activity();
        activity.Remove(missing);
        string wire = Json.WriteString(activity);
        await Post(fixture, wire);
        Message inbox = await database.Entities.Load<Message>().ExecuteEntityAsync();
        TeamsActivityDetails view = await Read(fixture, inbox.Id);
        Assert.That(view.ActivityType, Is.EqualTo("message"));
        Assert.That(view.Replyable, Is.False);
        Assert.That(await database.Entities.Load<TeamsMessageOrigin>(DB.Count()).ExecuteScalarAsync<long>(), Is.Zero);
        Assert.That((await database.Entities.Load<TeamsActivityObservation>().ExecuteEntityAsync()).RawActivity, Is.EqualTo(Encoding.UTF8.GetBytes(wire)));
    }

    /// <summary>Checks malformed typed content remains untrusted data after common trust qualification.</summary>
    /// <returns>The asynchronous qualification.</returns>
    [Test, Parallelizable]
    public async Task TypedInterpretationFailure_KeepsUnknownContentButCannotReply() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        Dictionary<string, object?> activity = TeamsWebhookFixture.Activity();
        activity["text"] = new Dictionary<string, object> { ["future"] = "not a typed SDK string" };
        activity["unknownExtension"] = new Dictionary<string, object> { ["proof"] = "user-content", ["state"] = "unknown-state",
            ["contentUrl"] = "ordinary label", ["link"] = "https://example.test/guide", ["signed"] = "https://file.invalid/doc?%74oken=private-signed-value" };
        await Post(fixture, Json.WriteString(activity));
        Message inbox = await database.Entities.Load<Message>().ExecuteEntityAsync();
        TeamsActivityDetails view = await Read(fixture, inbox.Id);
        Assert.That(view.Interpretation, Is.EqualTo("uninterpreted"));
        Assert.That(view.Replyable, Is.False);
        string content = Json.WriteString(view.Activity);
        Assert.That(content, Does.Contain("user-content").And.Contain("ordinary label").And.Contain("https://example.test/guide").And.Contain("unknown-state"));
        Assert.That(content, Does.Not.Contain("private-signed-value"));
        Assert.That(view.Omissions.Any(item => item.Path == "/unknownExtension/signed"), Is.True);
        Assert.That(await database.Entities.Load<TeamsMessageOrigin>(DB.Count()).ExecuteScalarAsync<long>(), Is.Zero);
    }

    /// <summary>Checks a persistence failure rolls back both lifecycle registry changes and event creation.</summary>
    /// <returns>The asynchronous qualification.</returns>
    [Test, Parallelizable]
    public async Task LifecycleObservation_FailureRollsBackMembershipAndInboxTogether() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        Dictionary<string, object?> activity = TeamsWebhookFixture.Activity();
        await Post(fixture, Json.WriteString(activity));
        database.Entities.DBClient.NonQuery("CREATE TRIGGER rejectactivity BEFORE INSERT ON teamsactivityobservation BEGIN SELECT RAISE(ABORT, 'fixture rejection'); END");
        activity["id"] = "removed";
        activity["type"] = "conversationUpdate";
        activity["membersRemoved"] = new[] { new Dictionary<string, object> { ["id"] = "28:" + TeamsWebhookFixture.ClientId } };
        await Post(fixture, Json.WriteString(activity), HttpStatusCode.InternalServerError);
        Assert.That((await database.Entities.Load<Backend.Models.Teams.TeamsTarget>().ExecuteEntityAsync()).Installed, Is.True);
        Assert.That(await database.Entities.Load<Message>(DB.Count()).ExecuteScalarAsync<long>(), Is.EqualTo(1));
        Assert.That(await database.Entities.Load<TeamsActivityObservation>(DB.Count()).ExecuteScalarAsync<long>(), Is.EqualTo(1));
    }

    /// <summary>Checks an old exact lifecycle delivery cannot reverse a later membership observation.</summary>
    /// <returns>The asynchronous qualification.</returns>
    [Test, Parallelizable]
    public async Task LifecycleExactReplay_DoesNotReviveRemovedMembership() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        Dictionary<string, object?> activity = TeamsWebhookFixture.Activity();
        activity["type"] = "conversationUpdate";
        activity["membersAdded"] = new[] { new Dictionary<string, object> { ["id"] = "28:" + TeamsWebhookFixture.ClientId } };
        string addWire = Json.WriteString(activity);
        await Post(fixture, addWire);
        activity["id"] = "removed";
        activity.Remove("membersAdded");
        activity["membersRemoved"] = new[] { new Dictionary<string, object> { ["id"] = "28:" + TeamsWebhookFixture.ClientId } };
        await Post(fixture, Json.WriteString(activity));
        Assert.That((await database.Entities.Load<Backend.Models.Teams.TeamsTarget>().ExecuteEntityAsync()).Installed, Is.False);
        await Post(fixture, addWire);
        Assert.That((await database.Entities.Load<Backend.Models.Teams.TeamsTarget>().ExecuteEntityAsync()).Installed, Is.False);
        Assert.That(await database.Entities.Load<Message>(DB.Count()).ExecuteScalarAsync<long>(), Is.EqualTo(2));
    }

    /// <summary>Checks current enabled principal, bot, tenant and transport conditions on retained event reads.</summary>
    /// <param name="scenario">The revoked read condition.</param>
    /// <returns>The asynchronous qualification.</returns>
    [TestCase("disabled"), TestCase("bot"), TestCase("tenant"), TestCase("integration-off"), Parallelizable]
    public async Task EventRead_RevalidatesCurrentAuthority(string scenario) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        Dictionary<string, object?> activity = TeamsWebhookFixture.Activity();
        activity["type"] = "typing";
        await Post(fixture, Json.WriteString(activity));
        Message inbox = await database.Entities.Load<Message>().ExecuteEntityAsync();
        Assert.That((await Read(fixture, inbox.Id)).Replyable, Is.False);
        if (scenario == "disabled")
            await database.Entities.Update<Backend.Models.Users.User>().Set(user => user.Enabled == false).Where(user => user.Id == database.RecipientId).ExecuteAsync();
        if (scenario == "bot")
            await database.Entities.Update<TeamsActivityObservation>().Set(row => row.BotAppId == "other").ExecuteAsync();
        Dictionary<string, string?> overrides = scenario == "tenant" ? new() { ["Teams:AllowedTenantIds:0"] = "d5e0d1e8-17a0-4dd4-a83b-52ae4e76a4ce" } :
            scenario == "integration-off" ? new() { ["Teams:Enabled"] = "false" } : new();
        using TeamsRoutingFixture request = new(database, overrides);
        using HttpResponseMessage denied = await Get(request, inbox.Id);
        Assert.That(denied.StatusCode, Is.EqualTo(scenario == "disabled" ? HttpStatusCode.Forbidden : HttpStatusCode.NotFound));
    }

    /// <summary>Checks native-parser fallback preserves the common JSON depth limit without counting quoted delimiters.</summary>
    /// <param name="arrays">The number of supplied nested arrays.</param>
    /// <param name="quoted">Whether delimiters are quoted user text.</param>
    /// <returns>The asynchronous qualification.</returns>
    [TestCase(63, false), TestCase(64, false), TestCase(100, true), Parallelizable]
    public async Task CommonEnvelope_DepthBoundAppliesBeforeTypedFallback(int arrays, bool quoted) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        Dictionary<string, object?> activity = TeamsWebhookFixture.Activity();
        object nested = "value";
        for (int index = 0; index < arrays; ++index)
            nested = new object[] { nested };
        activity["extension"] = quoted ? new string('[', arrays) + "\\\"quoted" + new string(']', arrays) : nested;
        string wire = Json.WriteString(activity);
        bool overlimit = !quoted && arrays == 64;
        await Post(fixture, wire, overlimit ? HttpStatusCode.BadRequest : HttpStatusCode.OK);
        Assert.That(await database.Entities.Load<TeamsActivityObservation>(DB.Count()).ExecuteScalarAsync<long>(), Is.EqualTo(overlimit ? 0 : 1));
        Assert.That(await database.Entities.Load<TeamsMessageOrigin>(DB.Count()).ExecuteScalarAsync<long>(), Is.EqualTo(overlimit ? 0 : 1));
    }

    /// <summary>Checks sign-in-only omissions preserve ordinary Submit fields with the same names.</summary>
    /// <param name="signIn">Whether this is the native sign-in callback context.</param>
    /// <returns>The asynchronous qualification.</returns>
    [TestCase(false), TestCase(true), Parallelizable]
    public async Task CredentialProjection_DistinguishesSignInFromOrdinarySubmit(bool signIn) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        Dictionary<string, object?> activity = TeamsWebhookFixture.Activity();
        activity.Remove("text");
        if (signIn) {
            activity["type"] = "invoke";
            activity["name"] = "signin/tokenExchange";
        }
        activity["value"] = new Dictionary<string, object> { ["state"] = "functional-state", ["token"] = "functional-token", ["code"] = "functional-code",
            ["verificationCode"] = "functional-verification", ["proof"] = "user-proof", ["recordJson"] = "user-record", ["accessToken"] = "secret-access" };
        await Post(fixture, Json.WriteString(activity), signIn ? HttpStatusCode.NotImplemented : HttpStatusCode.OK);
        Message inbox = await database.Entities.Load<Message>().ExecuteEntityAsync();
        TeamsActivityDetails view = await Read(fixture, inbox.Id);
        Dictionary<string, object> value = (Dictionary<string, object>)view.Activity["value"];
        foreach (string key in new[] { "state", "token", "code", "verificationCode" })
            Assert.That((string)value[key], signIn ? Does.Contain("withheld") : Does.StartWith("functional-"));
        Assert.That(value["proof"], Is.EqualTo("user-proof"));
        Assert.That(value["recordJson"], Is.EqualTo("user-record"));
        Assert.That(Json.WriteString(view), Does.Not.Contain("secret-access"));
        Assert.That(inbox.Body, Does.Not.Contain("secret-access"));
        if (!signIn) {
            TeamsMessageMetadata metadata = (await TeamsInboxRecords.Read(fixture, database.RecipientId, inbox.Id)).Teams;
            Assert.That(metadata.Submit.Data["state"], Is.EqualTo("functional-state"));
            Assert.That(metadata.Submit.Data["token"], Is.EqualTo("functional-token"));
            Assert.That(metadata.Submit.Data["proof"], Is.EqualTo("user-proof"));
            Assert.That(Json.WriteString(metadata), Does.Not.Contain("secret-access"));
        }
    }

}
