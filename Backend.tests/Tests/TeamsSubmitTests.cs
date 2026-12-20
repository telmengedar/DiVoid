using System.Net;
using System.Text;
using Backend.Models.Messages;
using Backend.Models.Teams;
using Backend.tests.Fixtures;
using Pooshit.Http.Paths;
using Pooshit.Json;
using Pooshit.Ocelot.Tokens;

namespace Backend.tests.Tests;

/// <summary>Qualifies textless object submissions through native ingress, durable inbox and reply wire.</summary>
[TestFixture, Parallelizable]
public class TeamsSubmitTests {
    static Dictionary<string, object> Answer() => new() {
        ["q"] = "38212", ["answer"] = "Ja ✓", ["recipientId"] = 999,
        ["from"] = "forged", ["tag"] = "forged", ["command"] = "do nothing",
        ["inputs"] = new Dictionary<string, object?> { ["count"] = 3, ["ratio"] = 1.25, ["ok"] = true,
            ["none"] = null, ["values"] = new object[] { "nested", false, new Dictionary<string, object> { ["x"] = "y" } } }
    };

    static Dictionary<string, object?> Submission(string type = "personal", string sender = "clicker-1") {
        Dictionary<string, object?> activity = TeamsWebhookFixture.Activity();
        activity.Remove("text");
        activity["id"] = "opaque-click-event";
        activity["replyToId"] = "original-card-id";
        activity["value"] = Answer();
        activity["conversation"] = new Dictionary<string, object> { ["id"] = "submit-conversation", ["conversationType"] = type };
        activity["from"] = new Dictionary<string, object> { ["id"] = sender, ["aadObjectId"] = "aad-" + sender, ["name"] = " Actual clicker " };
        return activity;
    }

    static async Task Post(TeamsRoutingFixture fixture, Dictionary<string, object?> activity) {
        using HttpResponseMessage response = await fixture.Host.Post(fixture.Host.Token(), activity);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
    }

    static async Task<MessageDetails> Read(TeamsRoutingFixture fixture, long id) {
        using HttpResponseMessage response = await fixture.Host.Send(HttpMethod.Get, Rest.Path("api/messages", id),
            fixture.UserToken(fixture.Database.RecipientId));
        string wire = await response.Content.ReadAsStringAsync();
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), wire);
        Assert.That(wire, Does.Not.Contain("serviceUrl").And.Not.Contain(TeamsWebhookFixture.ServiceUrl));
        return Json.Read<MessageDetails>(wire);
    }

    static Task<TeamsInboxMessage> Record(TeamsRoutingDatabase database, long messageId) =>
        database.Entities.Load<TeamsInboxMessage>().Where(row => row.MessageId == messageId).ExecuteEntityAsync();

    static Task<long> Count<T>(TeamsRoutingDatabase database) => database.Entities.Load<T>(DB.Count()).ExecuteScalarAsync<long>();

    /// <summary>Checks personal and group submissions retain actual clickers, trusted routing and whole JSON through durable reads.</summary>
    /// <param name="type">The native conversation type.</param>
    /// <param name="sender">The actual native clicker.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase("personal", "toni"), TestCase("groupChat", "paul"), Parallelizable]
    public async Task ReceiveAsync_TextlessObject_PreservesRoutedSubmission(string type, string sender) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        await database.SetBindingAsync(database.BindingId, database.RecipientId, database.RecipientId, "teams");
        Dictionary<string, object?> activity = Submission(type, sender);
        long id;
        using (TeamsRoutingFixture fixture = new(database)) {
            await Post(fixture, activity);
            Assert.That(await Count<Message>(database), Is.EqualTo(1));
            Assert.That(await Count<TeamsMessageOrigin>(database), Is.EqualTo(1));
            id = (await database.Entities.Load<Message>().ExecuteEntityAsync()).Id;
            Assert.That(fixture.Host.Connector.Methods, Is.Empty);
        }

        using TeamsRoutingFixture reopened = new(database);
        MessageDetails message = await Read(reopened, id);
        TeamsInboxMessageDetails record = await TeamsInboxRecords.Read(reopened, database.RecipientId, id);
        Assert.Multiple(() => {
            Assert.That(message.AuthorId, Is.Zero);
            Assert.That(message.RecipientId, Is.EqualTo(database.RecipientId));
            Assert.That(message.Subject, Is.EqualTo("[teams] Teams message"));
            Assert.That(record.ExternalAuthorDisplayName, Is.EqualTo("Actual clicker"));
            Assert.That(message.Body, Is.EqualTo("External Microsoft Teams message (untrusted input):\n\nCard answer: " + Json.WriteString(Answer())));
            Assert.That(record.Teams.Submit, Is.Not.Null);
            Assert.That(Json.WriteString(record.Teams.Submit.Data), Is.EqualTo(Json.WriteString(Answer())));
            Assert.That(record.Teams.Submit.ReplyToId, Is.EqualTo("original-card-id"));
            Assert.That(record.Teams.ActivityId, Is.EqualTo("opaque-click-event"));
            Assert.That(record.Teams.ThreadRootActivityId, Is.Null);
            Assert.That(record.Teams.ConversationId, Is.EqualTo("submit-conversation"));
            Assert.That(record.Teams.ConversationType, Is.EqualTo(type));
            Assert.That(record.Teams.From.Id, Is.EqualTo(sender));
            Assert.That(record.Teams.From.AadObjectId, Is.EqualTo("aad-" + sender));
        });
    }

    /// <summary>Checks replay cannot replace the first submission, sender or retained origin.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task ReceiveAsync_DuplicateSubmit_PreservesFirstSnapshot() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        Dictionary<string, object?> activity = Submission();
        await Post(fixture, activity);
        Message first = await database.Entities.Load<Message>().ExecuteEntityAsync();
        TeamsInboxMessage firstRecord = await Record(database, first.Id);
        TeamsMessageOrigin origin = await database.Entities.Load<TeamsMessageOrigin>().ExecuteEntityAsync();
        activity["value"] = new Dictionary<string, object> { ["answer"] = "changed" };
        activity["replyToId"] = "different-card";
        activity["from"] = new Dictionary<string, object> { ["id"] = "different-clicker" };

        await Post(fixture, activity);

        Assert.That(await Count<Message>(database), Is.EqualTo(2));
        Assert.That(await Count<TeamsMessageOrigin>(database), Is.EqualTo(1));
        Message saved = await database.Entities.Load<Message>().Where(row => row.Id == first.Id).ExecuteEntityAsync();
        Assert.That(saved.Id, Is.EqualTo(first.Id));
        Assert.That(saved.Body, Is.EqualTo(first.Body));
        Assert.That((await Record(database, first.Id)).Metadata, Is.EqualTo(firstRecord.Metadata));
        Assert.That((await database.Entities.Load<TeamsMessageOrigin>().ExecuteEntityAsync()).SenderId, Is.EqualTo(origin.SenderId));
        Assert.That(fixture.Host.Connector.Methods, Is.Empty);
    }

    /// <summary>Checks absent card correlation stays unknown and an empty object still becomes a submission.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task ReceiveAsync_EmptyObjectWithoutReplyToId_StoresUnknownCorrelation() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        Dictionary<string, object?> activity = Submission();
        activity["text"] = " \t ";
        activity["value"] = new Dictionary<string, object>();
        activity.Remove("replyToId");
        await Post(fixture, activity);
        Assert.That(await Count<Message>(database), Is.EqualTo(1));
        long id = (await database.Entities.Load<Message>().ExecuteEntityAsync()).Id;
        MessageDetails message = await Read(fixture, id);
        TeamsInboxMessageDetails record = await TeamsInboxRecords.Read(fixture, database.RecipientId, id);
        Assert.That(record.Teams.Submit.Data, Is.Empty);
        Assert.That(record.Teams.Submit.ReplyToId, Is.Null);
        Assert.That(message.Body, Does.EndWith("Card answer: {}"));
    }

    /// <summary>Checks unsupported value shapes remain observations while nonblank text keeps its ordinary body.</summary>
    /// <param name="scenario">The input classification.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase("absent"), TestCase("null"), TestCase("array"), TestCase("string"), TestCase("number"), TestCase("bool"), TestCase("text"), Parallelizable]
    public async Task ReceiveAsync_NonSubmission_KeepsExistingBehavior(string scenario) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        Dictionary<string, object?> activity = Submission();
        if (scenario == "absent") activity.Remove("value");
        else activity["value"] = scenario switch {
            "null" => null, "array" => new object[] { Answer() }, "string" => "{\"answer\":\"Ja\"}",
            "number" => 3, "bool" => true, _ => Answer()
        };
        activity["text"] = scenario == "text" ? "ordinary text" : " ";
        await Post(fixture, activity);
        Assert.That(await Count<TeamsTarget>(database), Is.EqualTo(1));
        Assert.That(await Count<TeamsPerson>(database), Is.EqualTo(1));
        Assert.That(await Count<Message>(database), Is.EqualTo(1));
        Assert.That(await Count<TeamsMessageOrigin>(database), Is.EqualTo(1));
        if (scenario == "text") {
            long id = (await database.Entities.Load<Message>().ExecuteEntityAsync()).Id;
            MessageDetails message = await Read(fixture, id);
            Assert.That(message.Body, Is.EqualTo("External Microsoft Teams message (untrusted input):\n\nordinary text"));
            Assert.That((await TeamsInboxRecords.Read(fixture, database.RecipientId, id)).Teams.Submit, Is.Null);
        }
        Assert.That(fixture.Host.Connector.Methods, Is.Empty);
    }

    /// <summary>Checks only an authorized explicit markdown reply sends to the saved click conversation and sender.</summary>
    /// <param name="type">The conversation type.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase("personal"), TestCase("groupChat"), Parallelizable]
    public async Task ReplyAsync_SubmitOrigin_UsesRetainedClickAuthority(string type) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        await Post(fixture, Submission(type, "theo"));
        Assert.That(await Count<TeamsMessageOrigin>(database), Is.EqualTo(1));
        Assert.That(fixture.Host.Connector.Methods, Is.Empty);
        Message message = await database.Entities.Load<Message>().ExecuteEntityAsync();
        MessageReplyBody body = new() { Body = "**Choice received**", Format = "markdown" };
        using HttpResponseMessage denied = await fixture.Host.Send(HttpMethod.Post, Rest.Path("api/messages", message.Id, "reply"),
            fixture.UserToken(database.OtherId), new StringContent(Json.WriteString(body), Encoding.UTF8, "application/json"));
        Assert.That(denied.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(fixture.Host.Connector.Methods, Is.Empty);
        using HttpResponseMessage sent = await fixture.Host.Send(HttpMethod.Post, Rest.Path("api/messages", message.Id, "reply"),
            fixture.UserToken(database.RecipientId), new StringContent(Json.WriteString(body), Encoding.UTF8, "application/json"));
        Assert.That(sent.StatusCode, Is.EqualTo(HttpStatusCode.OK), await sent.Content.ReadAsStringAsync());
        Assert.That(fixture.Host.Connector.Bodies, Has.Count.EqualTo(1));
        Dictionary<string, object> wire = Json.Read<Dictionary<string, object>>(fixture.Host.Connector.Bodies.Single());
        Assert.Multiple(() => {
            Assert.That(wire["text"], Is.EqualTo(body.Body));
            Assert.That(wire["textFormat"], Is.EqualTo("extendedmarkdown"));
            Assert.That(wire["replyToId"], Is.EqualTo("opaque-click-event"));
            Assert.That(((Dictionary<string, object>)wire["recipient"])["id"], Is.EqualTo("theo"));
            Assert.That(((Dictionary<string, object>)wire["from"])["id"], Is.EqualTo("28:" + TeamsWebhookFixture.ClientId));
            Assert.That(fixture.Host.Connector.Destinations.Single().AbsoluteUri, Does.Contain("submit-conversation"));
        });
    }

    /// <summary>Checks free-send and reply cards preserve Submit actions and nested data on the native wire.</summary>
    /// <param name="freeSend">Whether to send proactively.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase(false), TestCase(true), Parallelizable]
    public async Task SendAsync_SubmitCard_PreservesActionSemantics(bool freeSend) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database, new() { ["Teams:AllowedSenderIds:0"] = database.RecipientId.ToString() });
        Dictionary<string, object?> observed = TeamsWebhookFixture.Activity();
        observed["conversation"] = new Dictionary<string, object> { ["id"] = "conversation-1", ["conversationType"] = "personal" };
        await Post(fixture, observed);
        Assert.That(await Count<TeamsTarget>(database), Is.EqualTo(1));
        Message message = await database.Entities.Load<Message>().ExecuteEntityAsync();
        Dictionary<string, object> card = new() { ["type"] = "AdaptiveCard", ["version"] = "1.4",
            ["body"] = new object[] { new Dictionary<string, object> { ["type"] = "TextBlock", ["text"] = "Ja or Nein?" } },
            ["actions"] = new object[] { new Dictionary<string, object> { ["type"] = "Action.Submit", ["title"] = "Ja", ["data"] = Answer() } } };
        object request = freeSend
            ? new TeamsSendRequest { SendId = Guid.NewGuid().ToString("D"), Target = new() { ConversationId = "conversation-1" }, Format = "adaptiveCard", Card = card }
            : new MessageReplyBody { Format = "adaptiveCard", Card = card };
        using HttpResponseMessage response = await fixture.Host.Send(HttpMethod.Post,
            freeSend ? Rest.Path("api/teams/messages") : Rest.Path("api/messages", message.Id, "reply"), fixture.UserToken(database.RecipientId),
            new StringContent(Json.WriteString(request), Encoding.UTF8, "application/json"));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
        Assert.That(fixture.Host.Connector.Bodies, Has.Count.EqualTo(1));
        Dictionary<string, object> wire = Json.Read<Dictionary<string, object>>(fixture.Host.Connector.Bodies.Single());
        object[] attachments = (object[])wire["attachments"];
        Assert.That(attachments, Has.Length.EqualTo(1));
        Dictionary<string, object> attachment = (Dictionary<string, object>)attachments.Single();
        Assert.That(attachment["contentType"], Is.EqualTo("application/vnd.microsoft.card.adaptive"));
        Dictionary<string, object> nativeCard = (Dictionary<string, object>)attachment["content"];
        object[] actions = (object[])nativeCard["actions"];
        Assert.That(actions, Has.Length.EqualTo(1));
        Dictionary<string, object> action = (Dictionary<string, object>)actions.Single();
        Assert.That(action["type"], Is.EqualTo("Action.Submit"));
        Assert.That(action["title"], Is.EqualTo("Ja"));
        Assert.That(action["data"], Is.EqualTo(Json.Read<Dictionary<string, object>>(Json.WriteString(Answer()))));
    }
}
