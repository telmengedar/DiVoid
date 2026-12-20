using System.Net;
using System.Text;
using Backend.Models.Messages;
using Backend.tests.Fixtures;
using Pooshit.Http.Paths;
using Pooshit.Json;
using Pooshit.Ocelot.Tokens;

namespace Backend.tests.Tests;

/// <summary>Checks capability aliases, opaque event identifiers and exact supplied HTML attributes.</summary>
[TestFixture, Parallelizable]
public class TeamsActivityQaRegressionTests {
    const string Capability = "https://file.invalid/doc?tempauth=qa-metadata-capability";

    static async Task Post(TeamsRoutingFixture fixture, Dictionary<string, object?> activity, HttpStatusCode expected = HttpStatusCode.OK) {
        using HttpResponseMessage response = await fixture.Host.PostBody(fixture.Host.Token(), new StringContent(Json.WriteString(activity), Encoding.UTF8, "application/json"));
        Assert.That(response.StatusCode, Is.EqualTo(expected), await response.Content.ReadAsStringAsync());
    }

    static async Task<TeamsActivityDetails> Read(TeamsRoutingFixture fixture, long id) {
        using HttpResponseMessage response = await fixture.Host.Send(HttpMethod.Get, Rest.Path("api/messages", id, "teams/activity"), fixture.UserToken(fixture.Database.RecipientId));
        string body = await response.Content.ReadAsStringAsync();
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), body);
        Assert.That(body, Does.Not.Contain("qa-metadata-capability"));
        return Json.Read<TeamsActivityDetails>(body);
    }

    /// <summary>Checks all ordinary public snapshot aliases use the same capability boundary as detailed content.</summary>
    /// <param name="field">The native supplied metadata field.</param>
    /// <returns>The asynchronous qualification.</returns>
    [TestCase("event-name"), TestCase("message-name"), TestCase("sender-name"), TestCase("mention-text"), TestCase("activity-id"), TestCase("attachment-name"), Parallelizable]
    public async Task PublicInboxAliases_WithholdCapabilitiesWithoutChangingPrivateOrigin(string field) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        Dictionary<string, object?> activity = TeamsWebhookFixture.Activity();
        if (field == "event-name") activity["type"] = "event";
        if (field is "event-name" or "message-name") activity["name"] = Capability;
        if (field == "sender-name") activity["from"] = new Dictionary<string, object> { ["id"] = "sender-1", ["name"] = Capability };
        if (field == "activity-id") activity["id"] = Capability;
        if (field == "attachment-name") activity["attachments"] = new[] { new Dictionary<string, object> { ["name"] = Capability, ["contentType"] = "application/octet-stream" } };
        if (field == "mention-text") activity["entities"] = new[] { new Dictionary<string, object> {
            ["type"] = "mention", ["text"] = Capability, ["mentioned"] = new Dictionary<string, object> { ["id"] = "mention-1", ["name"] = "label" } } };
        await Post(fixture, activity);
        Message inbox = await database.Entities.Load<Message>().ExecuteEntityAsync();
        TeamsActivityObservation raw = await database.Entities.Load<TeamsActivityObservation>().ExecuteEntityAsync();
        Assert.That(Encoding.UTF8.GetString(raw.RawActivity), Does.Contain("qa-metadata-capability"));
        TeamsActivityDetails view = await Read(fixture, inbox.Id);
        Assert.That(view.Omissions, Is.Not.Empty);
        foreach (string route in new[] { Rest.Path("api/messages", inbox.Id), Rest.PathQuery(new QueryParameters("messageId", inbox.Id), "api/teams/inbox-messages") }) {
            using HttpResponseMessage response = await fixture.Host.Send(HttpMethod.Get, route, fixture.UserToken(database.RecipientId));
            string body = await response.Content.ReadAsStringAsync();
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), body);
            Assert.That(body, Does.Not.Contain("qa-metadata-capability"));
        }
        if (field == "activity-id")
            Assert.That((await database.Entities.Load<TeamsMessageOrigin>().ExecuteEntityAsync()).ActivityId, Is.EqualTo(Capability));
        Assert.That(fixture.Host.Connector.Methods, Is.Empty);
    }

    /// <summary>Checks opaque optional conversation identifiers are content rather than common trust requirements.</summary>
    /// <param name="conflictingTenant">Whether the common tenant envelope is invalid.</param>
    /// <returns>The asynchronous qualification.</returns>
    [TestCase(false), TestCase(true), Parallelizable]
    public async Task OpaqueConversationId_RetainedOnlyAfterValidCommonTrust(bool conflictingTenant) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        Dictionary<string, object?> activity = TeamsWebhookFixture.Activity();
        activity["type"] = "futureActivity";
        activity["conversation"] = new Dictionary<string, object> { ["id"] = new Dictionary<string, object> { ["future"] = "opaque" },
            ["tenantId"] = conflictingTenant ? Guid.NewGuid().ToString() : TeamsWebhookFixture.TenantId };
        await Post(fixture, activity, conflictingTenant ? HttpStatusCode.Forbidden : HttpStatusCode.OK);
        Assert.That(await database.Entities.Load<TeamsActivityObservation>(DB.Count()).ExecuteScalarAsync<long>(), Is.EqualTo(conflictingTenant ? 0 : 1));
        Assert.That(await database.Entities.Load<TeamsMessageOrigin>(DB.Count()).ExecuteScalarAsync<long>(), Is.Zero);
        if (!conflictingTenant) {
            Message inbox = await database.Entities.Load<Message>().ExecuteEntityAsync();
            TeamsActivityDetails view = await Read(fixture, inbox.Id);
            Assert.That(view.Interpretation, Is.EqualTo("uninterpreted"));
            Assert.That(view.Replyable, Is.False);
            Assert.That(Json.WriteString(view.Activity["conversation"]), Does.Contain("opaque"));
        }
    }

    /// <summary>Checks emote meaning is taken from the actual supplied attribute rather than a similar name or quoted value.</summary>
    /// <param name="image">The supplied image element.</param>
    /// <param name="meaning">The expected supplied meaning.</param>
    /// <returns>The asynchronous qualification.</returns>
    [TestCase("<img data-alt='😂' alt='😢' />", "😢")]
    [TestCase("<img title=\"quoted alt='😂'\" alt='😢' />", "😢")]
    [TestCase("<img data-note='>' data-alt='😂' alt='😢' />", "😢")]
    [TestCase("<img data-alt='😂' />", "[image: meaning not supplied]")]
    [Parallelizable]
    public async Task EmoteMeaning_UsesExactHtmlAttribute(string image, string meaning) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        Dictionary<string, object?> activity = TeamsWebhookFixture.Activity();
        activity["text"] = "<span>before" + image + "after</span>";
        activity["textFormat"] = "xml";
        await Post(fixture, activity);
        Message inbox = await database.Entities.Load<Message>().ExecuteEntityAsync();
        TeamsActivityDetails view = await Read(fixture, inbox.Id);
        Assert.That(view.ReadableText, Is.EqualTo("before" + meaning + "after"));
        Assert.That(inbox.Body, Does.Contain("before" + meaning + "after"));
        Assert.That((string)view.Activity["text"], Is.EqualTo(activity["text"]));
    }
    /// <summary>Checks an update with a fresh native identifier cannot acquire original-message reply authority.</summary>
    /// <returns>The asynchronous qualification.</returns>
    [Test, Parallelizable]
    public async Task FreshUpdateWithoutOriginal_NeverCreatesReplyOrigin() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        Dictionary<string, object?> activity = TeamsWebhookFixture.Activity();
        activity["type"] = "messageUpdate";
        await Post(fixture, activity);
        Assert.That(await database.Entities.Load<TeamsActivityObservation>(DB.Count()).ExecuteScalarAsync<long>(), Is.EqualTo(1));
        Assert.That(await database.Entities.Load<TeamsMessageOrigin>(DB.Count()).ExecuteScalarAsync<long>(), Is.Zero);
        Message inbox = await database.Entities.Load<Message>().ExecuteEntityAsync();
        Assert.That((await Read(fixture, inbox.Id)).Replyable, Is.False);
    }

    /// <summary>Checks a nonreplyable event's loaded raw content is denied at logical expiry.</summary>
    /// <returns>The asynchronous qualification.</returns>
    [Test, Parallelizable]
    public async Task ExpiredNonreplyEvent_DeniesLoadedRawWithoutOriginGuard() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        Dictionary<string, object?> activity = TeamsWebhookFixture.Activity();
        activity["type"] = "typing";
        await Post(fixture, activity);
        Message inbox = await database.Entities.Load<Message>().ExecuteEntityAsync();
        Assert.That((await Read(fixture, inbox.Id)).Replyable, Is.False);
        Assert.That(await database.Entities.Load<TeamsMessageOrigin>(DB.Count()).ExecuteScalarAsync<long>(), Is.Zero);
        using HttpResponseMessage consumed = await fixture.Host.Send(HttpMethod.Delete, Rest.Path("api/messages", inbox.Id), fixture.UserToken(database.RecipientId));
        Assert.That(consumed.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        await database.Entities.Update<TeamsActivityObservation>().Set(row => row.ExpiresAt == 1L).Where(row => row.MessageId == inbox.Id).ExecuteAsync();
        using HttpResponseMessage response = await fixture.Host.Send(HttpMethod.Get, Rest.Path("api/messages", inbox.Id, "teams/activity"), fixture.UserToken(database.RecipientId));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }

    /// <summary>Checks registry label aliases disclose capability omissions while retaining private values and ordinary labels.</summary>
    /// <param name="field">The registry label projection.</param>
    /// <param name="capability">Whether the supplied label contains a private capability.</param>
    /// <returns>The asynchronous qualification.</returns>
    [TestCase("person", true), TestCase("team", true), TestCase("channel", true)]
    [TestCase("person", false), TestCase("team", false), TestCase("channel", false)]
    [Parallelizable]
    public async Task PublicRegistryLabels_WithholdCapabilitiesAndPreservePrivateValues(string field, bool capability) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        string label = capability ? Capability : "ordinary supplied label";
        Dictionary<string, object?> activity = TeamsWebhookFixture.Activity();
        activity["conversation"] = new Dictionary<string, object> { ["id"] = "conversation-1", ["conversationType"] = "channel" };
        activity["from"] = new Dictionary<string, object> { ["id"] = "sender-1", ["name"] = field == "person" ? label : "Sender" };
        activity["channelData"] = new Dictionary<string, object> {
            ["tenant"] = new Dictionary<string, object> { ["id"] = TeamsWebhookFixture.TenantId },
            ["team"] = new Dictionary<string, object> { ["id"] = "team-1", ["name"] = field == "team" ? label : "Team" },
            ["channel"] = new Dictionary<string, object> { ["id"] = "channel-1", ["name"] = field == "channel" ? label : "Channel" }
        };
        await Post(fixture, activity);
        string resource = field == "person" ? "people" : "targets";
        using HttpResponseMessage response = await fixture.Host.Send(HttpMethod.Get, Rest.Path("api/teams", resource), fixture.UserToken(database.RecipientId));
        string body = await response.Content.ReadAsStringAsync();
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), body);
        Assert.That(body, capability ? Does.Contain("private capability withheld").And.Not.Contain("qa-metadata-capability") : Does.Contain(label));
        Backend.Models.Teams.TeamsTarget target = await database.Entities.Load<Backend.Models.Teams.TeamsTarget>().ExecuteEntityAsync();
        string stored = field == "person" ? (await database.Entities.Load<Backend.Models.Teams.TeamsPerson>().ExecuteEntityAsync()).DisplayName :
            field == "team" ? target.TeamName : target.ChannelName;
        Assert.That(stored, Is.EqualTo(label));
        Assert.That(target.ConversationId, Is.EqualTo("conversation-1"));
        Assert.That(target.Installed, Is.True);
    }

}
