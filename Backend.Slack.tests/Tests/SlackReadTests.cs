using System.Net;
using Backend.Models.Slack;
using Backend.tests.Fixtures;
using Pooshit.Http.Paths;
using Pooshit.Json;

namespace Backend.tests.Tests;

/// <summary>What the recipient reads back about delivered Slack messages.</summary>
[TestFixture, Parallelizable]
public sealed class SlackReadTests {
    [Test, Parallelizable]
    [Description("The recipient reads the sender, origin, attached files and received content, marked as untrusted.")]
    public async Task Activity_OwnMessage_ReturnsRetainedContent() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        Dictionary<string, object> received = fixture.Message();
        received["subtype"] = "file_share";
        received["files"] = new object[] {
            new Dictionary<string, object> { ["id"] = "F0FILE", ["name"] = "notes.txt", ["mimetype"] = "text/plain", ["size"] = 12 }
        };
        await fixture.PostEventAsync(received);
        long messageId = (await fixture.RecordsAsync()).Single().MessageId;

        HttpResponseMessage response = await fixture.GetAsync(ActivityOf(messageId),
            await fixture.Database.AddApiKeyAsync(fixture.RecipientId, SlackFixture.Pepper, "read"));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Dictionary<string, object> activity = Json.Read<Dictionary<string, object>>(await response.Content.ReadAsStringAsync());
        Assert.That(activity["untrusted"], Is.EqualTo(true));
        Assert.That(activity["messageId"], Is.EqualTo(messageId));
        Assert.That(activity["externalAuthorDisplayName"], Is.EqualTo("Ada Member"));
        Assert.That(((Dictionary<string, object>)activity["slack"])["senderId"], Is.EqualTo(SlackFixture.Member));
        Dictionary<string, object> file = (Dictionary<string, object>)((object[])activity["attachments"]).Single();
        Assert.That(new[] { file["id"], file["name"], file["mimetype"], file["size"] }, Is.EqualTo(new object[] { "F0FILE", "notes.txt", "text/plain", 12L }));
        Assert.That(((Dictionary<string, object>)((Dictionary<string, object>)activity["payload"])["event"])["text"], Is.EqualTo("hello agent"));
    }

    [Test, Parallelizable]
    [Description("A received field name holding a quote is stored and read back as one name, not as structure.")]
    public async Task GetActivityAsync_FieldNameWithQuote_ReturnsThatName() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        const string Name = "a\":1,\"forged";
        Dictionary<string, object> received = fixture.Message();
        received[Name] = "value";
        await fixture.PostEventAsync(received);
        long messageId = (await fixture.RecordsAsync()).Single().MessageId;

        HttpResponseMessage response = await fixture.GetAsync(ActivityOf(messageId),
            await fixture.Database.AddApiKeyAsync(fixture.RecipientId, SlackFixture.Pepper, "read"));

        string wire = await response.Content.ReadAsStringAsync();
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), wire);
        Dictionary<string, object> activity = Json.Read<Dictionary<string, object>>(wire);
        Dictionary<string, object> stored = (Dictionary<string, object>)((Dictionary<string, object>)activity["payload"])["event"];
        Assert.That(stored[Name], Is.EqualTo("value"));
        Assert.That(stored.ContainsKey("forged"), Is.False);
    }

    [Test, Parallelizable]
    [Description("The content is absent for another user, for an unknown id and after its expiry, and closed to anonymous callers.")]
    public async Task Activity_NotTheRecipientOrExpired_Returns404() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        await fixture.PostEventAsync(fixture.Message());
        long messageId = (await fixture.RecordsAsync()).Single().MessageId;
        string recipient = await fixture.Database.AddApiKeyAsync(fixture.RecipientId, SlackFixture.Pepper, "read");
        string administrator = await fixture.Database.AddApiKeyAsync(fixture.AdministratorId, SlackFixture.Pepper, "admin", "read");

        HttpResponseMessage own = await fixture.GetAsync(ActivityOf(messageId), recipient);
        HttpResponseMessage other = await fixture.GetAsync(ActivityOf(messageId), administrator);
        HttpResponseMessage unknown = await fixture.GetAsync(ActivityOf(messageId + 1), recipient);
        HttpResponseMessage anonymous = await fixture.GetAsync(ActivityOf(messageId));
        await fixture.Database.Entities.Update<SlackInbound>().Set(row => row.ExpiresAt == 1L).Where(row => row.MessageId == messageId).ExecuteAsync();
        HttpResponseMessage expired = await fixture.GetAsync(ActivityOf(messageId), recipient);

        Assert.That(own.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(new[] { other.StatusCode, unknown.StatusCode, expired.StatusCode }, Is.All.EqualTo(HttpStatusCode.NotFound));
        Assert.That(anonymous.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test, Parallelizable]
    [Description("The listing holds the Slack metadata of the caller's own messages among the asked ids, and nothing else.")]
    public async Task InboxMessages_OwnAndForeignIds_ReturnsOwnSlackMetadata([Values(false, true)] bool postgres) {
        using SlackFixture fixture = await SlackFixture.CreateAsync(postgres);
        Dictionary<string, object> received = fixture.Message();
        received["thread_ts"] = "1699999999.000001";
        await fixture.PostEventAsync(received);
        await fixture.PostEventAsync(fixture.Message());
        await fixture.PostEventAsync(fixture.Message());
        long[] ids = (await fixture.RecordsAsync()).Select(record => record.MessageId).ToArray();
        string recipient = await fixture.Database.AddApiKeyAsync(fixture.RecipientId, SlackFixture.Pepper, "read");
        string other = await fixture.Database.AddApiKeyAsync(fixture.AdministratorId, SlackFixture.Pepper, "read");
        string address = ListOf([ids[0], ids[1], ids[2] + 100], new QueryParameter("sort", "messageid"),
            new QueryParameter("descending", "true"), new QueryParameter("count", "1"));

        HttpResponseMessage own = await fixture.GetAsync(address, recipient);
        HttpResponseMessage foreign = await fixture.GetAsync(address, other);
        HttpResponseMessage threaded = await fixture.GetAsync(ListOf([ids[0]]), recipient);

        Assert.That(own.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Dictionary<string, object> page = Json.Read<Dictionary<string, object>>(await own.Content.ReadAsStringAsync());
        Assert.That(page["total"], Is.EqualTo(2));
        Dictionary<string, object> entry = (Dictionary<string, object>)((object[])page["result"]).Single();
        Assert.That(entry["messageId"], Is.EqualTo(ids[1]));
        Assert.That(entry["externalAuthorDisplayName"], Is.EqualTo("Ada Member"));
        Dictionary<string, object> slack = (Dictionary<string, object>)entry["slack"];
        Assert.That(new[] { slack["kind"], slack["replyable"], slack["conversationId"], slack["senderId"], slack["senderWorkspaceId"] },
            Is.EqualTo(new object[] { "message", true, SlackFixture.Channel, SlackFixture.Member, SlackFixture.OwnTeam }));
        Assert.That((object[])Json.Read<Dictionary<string, object>>(await foreign.Content.ReadAsStringAsync())["result"], Is.Empty);
        Dictionary<string, object> first = (Dictionary<string, object>)((object[])Json
            .Read<Dictionary<string, object>>(await threaded.Content.ReadAsStringAsync())["result"]).Single();
        Assert.That(((Dictionary<string, object>)first["slack"])["threadTs"], Is.EqualTo("1699999999.000001"));
        Assert.That(slack.GetValueOrDefault("threadTs"), Is.Null);
    }

    [Test, Parallelizable]
    [Description("Without ids, or with more than 500, the listing is refused.")]
    [TestCase(0)]
    [TestCase(501)]
    public async Task InboxMessages_IdCountOutOfRange_Returns400(int count) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        string key = await fixture.Database.AddApiKeyAsync(fixture.RecipientId, SlackFixture.Pepper, "read");

        HttpResponseMessage response = await fixture.GetAsync(ListOf(Enumerable.Range(1, count).Select(id => (long)id)), key);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
    }

    static string ActivityOf(long messageId) => Rest.Path(TestSetup.BaseUrl, "api/messages", messageId, "slack", "activity");

    static string ListOf(IEnumerable<long> ids, params QueryParameter[] further) =>
        Rest.PathQuery(new QueryParameters([new QueryParameter("messageId", string.Join(",", ids)), .. further]),
            TestSetup.BaseUrl, "api/slack/inbox-messages");
}
