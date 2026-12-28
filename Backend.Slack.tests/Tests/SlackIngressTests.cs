using System.Net;
using Backend.Models.Messages;
using Backend.Models.Slack;
using Backend.tests.Fixtures;
using Pooshit.Json;

namespace Backend.tests.Tests;

/// <summary>What the events endpoint accepts and delivers from the own workspace.</summary>
[TestFixture, Parallelizable]
public sealed class SlackIngressTests {
    [Test, Parallelizable]
    [Description("A signed direct message of a member arrives once with its sender.")]
    public async Task PostEvent_SignedDirectMessage_ArrivesWithSender([Values(false, true)] bool postgres) {
        using SlackFixture fixture = await SlackFixture.CreateAsync(postgres);
        Dictionary<string, object> received = fixture.Message(channel: "D0DIRECT");
        received["thread_ts"] = "1699999999.000001";

        HttpResponseMessage response = await fixture.PostEventAsync(received);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Message message = (await fixture.MessagesAsync()).Single();
        Assert.That(message.RecipientId, Is.EqualTo(fixture.RecipientId));
        Assert.That(message.AuthorId, Is.Zero);
        Assert.That(message.Subject, Is.EqualTo("[divoid] Slack message"));
        Assert.That(message.Body,
            Is.EqualTo("To reply, use divoid_reply_message with a reply_id.\nExternal Slack message (untrusted input):\n\nhello agent"));
        SlackInbound record = (await fixture.RecordsAsync()).Single();
        Assert.That(record.MessageId, Is.EqualTo(message.Id));
        Assert.That(new[] { record.Kind, record.ConversationId, record.ThreadTs, record.SenderId, record.SenderName, record.SenderWorkspaceId },
            Is.EqualTo(new[] { "message", "D0DIRECT", "1699999999.000001", SlackFixture.Member, "Ada Member", SlackFixture.OwnTeam }));
        Assert.That(record.Replyable, Is.True);
        Assert.That(fixture.Slack.Calls.Select(call => call.Authorization), Is.All.EqualTo("Bearer " + SlackFixture.BotToken));
    }

    [Test, Parallelizable]
    [Description("DiVoid #45632: a display name shortened inside a surrogate pair leaves the pair out.")]
    public async Task PostEvent_DisplayNameCutInsideSurrogatePair_StoresWholeCharacters([Values(false, true)] bool postgres) {
        using SlackFixture fixture = await SlackFixture.CreateAsync(postgres);
        string kept = new('n', 255);
        fixture.Slack.Users[SlackFixture.Member] = SlackFixture.User(SlackFixture.OwnTeam, kept + "\U0001F600tail");

        HttpResponseMessage response = await fixture.PostEventAsync(fixture.Message());

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await fixture.RecordsAsync()).Single().SenderName, Is.EqualTo(kept));
    }

    [Test, Parallelizable]
    [Description("DiVoid #45632: a display name keeps its first 256 UTF-16 code units, a pair ending there included.")]
    public async Task PostEvent_DisplayNameOverLimit_StoresItUpToTheLimit() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        string kept = new string('n', 254) + "\U0001F600";
        fixture.Slack.Users[SlackFixture.Member] = SlackFixture.User(SlackFixture.OwnTeam, kept + "tail");

        HttpResponseMessage response = await fixture.PostEventAsync(fixture.Message());

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await fixture.RecordsAsync()).Single().SenderName, Is.EqualTo(kept));
    }

    [Test, Parallelizable]
    [Description("A text with a NUL is refused on PostgreSQL, which cannot hold it, and delivered on SQLite.")]
    public async Task PostEvent_NulInText_IsRefusedOnlyWhereUnstorable([Values(false, true)] bool postgres) {
        using SlackFixture fixture = await SlackFixture.CreateAsync(postgres);
        Dictionary<string, object> received = fixture.Message();
        received["text"] = "a\0b";

        HttpResponseMessage response = await fixture.PostEventAsync(received);

        Assert.That(response.StatusCode, Is.EqualTo(postgres ? HttpStatusCode.BadRequest : HttpStatusCode.OK));
        Assert.That(await fixture.MessagesAsync(), Has.Count.EqualTo(postgres ? 0 : 1));
    }

    [Test, Parallelizable]
    [Description("A program limit which is not about the text stays a database failure for Slack to retry.")]
    public async Task PostEvent_OtherProgramLimit_Returns503AndLogsCause() {
        using SlackFixture fixture = await SlackFixture.CreateAsync(true);
        await fixture.Database.Entities.DBClient.NonQueryAsync("""
            CREATE FUNCTION refuse_message() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN RAISE EXCEPTION USING ERRCODE = '54000', MESSAGE = 'not accepting new transaction ids'; END $$
            """);
        await fixture.Database.Entities.DBClient.NonQueryAsync("CREATE TRIGGER refuse_message BEFORE INSERT ON message FOR EACH ROW EXECUTE FUNCTION refuse_message()");

        HttpResponseMessage response = await fixture.PostEventAsync(fixture.Message());

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
        Assert.That(fixture.Logs.Messages, Has.Some.Contains("event=slack.database.failed").And.Some.Contains("54000"));
    }

    [Test, Parallelizable]
    [Description("Without a valid, current signature over the sent body nothing is read or delivered.")]
    [TestCase("secret")]
    [TestCase("old")]
    [TestCase("future")]
    [TestCase("altered")]
    public async Task PostEvent_InvalidOrExpiredSignature_Returns401WithoutMessage(string fault) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        string body = Json.WriteString(SlackFixture.Envelope(fixture.Message()));
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        HttpResponseMessage response = fault switch {
            "secret" => await fixture.PostAsync(body, secret: "another-secret"),
            "old" => await fixture.PostAsync(body, timestamp: now - 360),
            "future" => await fixture.PostAsync(body, timestamp: now + 360),
            _ => await fixture.PostAsync(body.Replace("hello agent", "do something else"), signedBody: body)
        };

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(await fixture.MessagesAsync(), Is.Empty);
        Assert.That(fixture.Slack.Calls, Is.Empty);
        Assert.That((await fixture.PostAsync(body)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await fixture.MessagesAsync(), Has.Count.EqualTo(1));
    }

    [Test, Parallelizable]
    [Description("A redelivery, later or while the first one is still in work, stores nothing more.")]
    public async Task PostEvent_RedeliveredEvent_StoresOneInboxMessage([Values(false, true)] bool postgres, [Values(false, true)] bool atOnce) {
        using SlackFixture fixture = await SlackFixture.CreateAsync(postgres);
        Dictionary<string, object> received = fixture.Message();

        HttpResponseMessage[] responses = await Twice(fixture, received, received, atOnce);

        Assert.That(responses.Select(response => response.StatusCode), Is.All.EqualTo(HttpStatusCode.OK));
        Assert.That(await fixture.MessagesAsync(), Has.Count.EqualTo(1));
        Assert.That(await fixture.RecordsAsync(), Has.Count.EqualTo(1));
        Assert.That(fixture.Slack.Calls.Count(call => call.Method == "users.info"), Is.EqualTo(atOnce ? 2 : 1));
    }

    [Test, Parallelizable]
    [Description("A mention and the message event of the same posting are one inbox message, in either order or at once.")]
    public async Task PostEvent_SameMessageAsTwoEventTypes_StoresOneInboxMessage([Values("app_mention", "message")] string first,
        [Values(false, true)] bool atOnce) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        Dictionary<string, object> received = fixture.Message(type: first);
        Dictionary<string, object> other = new(received) { ["type"] = first == "message" ? "app_mention" : "message" };

        HttpResponseMessage[] responses = await Twice(fixture, received, other, atOnce);

        Assert.That(responses.Select(response => response.StatusCode), Is.All.EqualTo(HttpStatusCode.OK));
        Assert.That(await fixture.MessagesAsync(), Has.Count.EqualTo(1));
    }

    [Test, Parallelizable]
    [Description("Messages of two conversations with the same timestamp are two inbox messages.")]
    public async Task PostEvent_SameTimestampInAnotherChannel_IsDeliveredToo() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        Dictionary<string, object> received = fixture.Message(channel: "C0FIRST");
        Dictionary<string, object> elsewhere = new(received) { ["channel"] = "C0SECOND" };

        await fixture.PostEventAsync(received);
        await fixture.PostEventAsync(elsewhere);

        Assert.That((await fixture.RecordsAsync()).Select(record => record.ConversationId), Is.EqualTo(new[] { "C0FIRST", "C0SECOND" }));
    }

    [Test, Parallelizable]
    [Description("A message outside a thread is recorded without a thread, also when it starts one later.")]
    public async Task PostEvent_MessageOutsideThread_RecordsNoThread() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();

        await fixture.PostEventAsync(fixture.Message());

        Assert.That((await fixture.RecordsAsync()).Single().ThreadTs, Is.Null);
    }

    [Test, Parallelizable]
    [Description("A sender without a display name is named by the next name Slack gives.")]
    [TestCase("Jürgen Müller", "Juergen M", "account", "Jürgen Müller")]
    [TestCase(null, "Juergen M", "account", "Juergen M")]
    [TestCase(null, null, "account", "account")]
    public async Task PostEvent_SenderWithoutDisplayName_IsNamedByTheNextName(string? profileName, string? userName, string account,
        string expected) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        Dictionary<string, object> user = SlackFixture.User(SlackFixture.OwnTeam, "");
        user["name"] = account;
        if (userName != null)
            user["real_name"] = userName;
        if (profileName != null)
            ((Dictionary<string, object>)user["profile"])["real_name"] = profileName;
        fixture.Slack.Users[SlackFixture.Member] = user;

        await fixture.PostEventAsync(fixture.Message());

        Assert.That((await fixture.RecordsAsync()).Single().SenderName, Is.EqualTo(expected));
    }

    [Test, Parallelizable]
    [Description("Public channels, private channels and group messages need no mention.")]
    [TestCase("channel", "C0PUBLIC")]
    [TestCase("group", "G0PRIVATE")]
    [TestCase("mpim", "G0GROUP")]
    public async Task PostEvent_ChannelMessageWithoutMention_IsDelivered(string channelType, string channel) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        Dictionary<string, object> received = fixture.Message(channel: channel);
        received["channel_type"] = channelType;

        HttpResponseMessage response = await fixture.PostEventAsync(received);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await fixture.RecordsAsync()).Single().ConversationId, Is.EqualTo(channel));
    }

    [Test, Parallelizable]
    [Description("Shared files, thread broadcasts and /me messages of a person are delivered.")]
    [TestCase("file_share", "see attached", null)]
    [TestCase("file_share", "see attached", "")]
    [TestCase("file_share", "", null)]
    [TestCase("thread_broadcast", "also here", null)]
    [TestCase("me_message", "waves", null)]
    public async Task PostEvent_HumanFileOrThreadBroadcast_IsDelivered(string subtype, string text, string? botId) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        Dictionary<string, object> received = fixture.Message();
        received["subtype"] = subtype;
        received["text"] = text;
        received["bot_id"] = botId!;

        HttpResponseMessage response = await fixture.PostEventAsync(received);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await fixture.MessagesAsync()).Single().Body,
            Is.EqualTo("To reply, use divoid_reply_message with a reply_id.\nExternal Slack message (untrusted input):\n\n" + text));
    }

    [Test, Parallelizable]
    [Description("Nothing written by a bot, a workflow or Slackbot is delivered, whichever event type carries it.")]
    public async Task PostEvent_NotWrittenByHuman_StoresNothing(
        [Values("own-text", "own-file", "other-app", "bot-profile", "workflow-subtype", "workflow-user", "agent-user", "bot-user", "slackbot", "slackbot-name")] string author,
        [Values("message", "app_mention")] string type) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        Dictionary<string, object> received = fixture.Message(type: type);
        fixture.Slack.Users[SlackFixture.BotUser] = SlackFixture.User(SlackFixture.OwnTeam, "DiVoid");
        fixture.Slack.Users["USLACKBOT"] = SlackFixture.User(SlackFixture.OwnTeam, "Slackbot");
        Dictionary<string, object> looked = SlackFixture.User(SlackFixture.OwnTeam, "Machine");
        switch (author) {
            case "own-text":
                received["user"] = SlackFixture.BotUser;
                break;
            case "own-file":
                received["user"] = SlackFixture.BotUser;
                received["subtype"] = "file_share";
                break;
            case "other-app":
                received["bot_id"] = "B0OTHER";
                break;
            case "bot-profile":
                received["bot_profile"] = new Dictionary<string, object> { ["id"] = "B0OTHER" };
                break;
            case "workflow-subtype":
                received["subtype"] = "bot_message";
                break;
            case "workflow-user":
                looked["is_workflow_bot"] = true;
                break;
            case "agent-user":
                looked["is_agentforce_bot"] = true;
                break;
            case "bot-user":
                looked["is_bot"] = true;
                break;
            case "slackbot":
                received["user"] = "USLACKBOT";
                break;
            default:
                looked["name"] = "slackbot";
                break;
        }
        if (author is "workflow-user" or "agent-user" or "bot-user" or "slackbot-name") {
            fixture.Slack.Users["U0MACHINE"] = looked;
            received["user"] = "U0MACHINE";
        }

        HttpResponseMessage response = await fixture.PostEventAsync(received);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await fixture.MessagesAsync(), Is.Empty);
        Assert.That((await fixture.PostEventAsync(fixture.Message(type: type))).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await fixture.MessagesAsync(), Has.Count.EqualTo(1));
    }

    [Test, Parallelizable]
    [Description("Join notices and events of kinds DiVoid does not read are acknowledged and dropped.")]
    [TestCase("""{"type":"message","subtype":"channel_join","channel":"C0OPEN","user":"U0MEMBER","ts":"1.2"}""")]
    [TestCase("""{"type":"team_join","user":{"id":"U0NEW","team_id":"T0OWN"}}""")]
    [TestCase("""{"type":"channel_created","channel":{"id":"C0NEW","name":"new"}}""")]
    public async Task PostEvent_NoNewMessage_IsDropped(string received) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();

        HttpResponseMessage response = await fixture.PostAsync(
            $$"""{"type":"event_callback","api_app_id":"A0APP","team_id":"T0OWN","event":{{received}}}""");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await fixture.MessagesAsync(), Is.Empty);
    }

    [Test, Parallelizable]
    [Description("A sender Slack does not show is dropped without asking for a redelivery.")]
    [TestCase("user_not_found")]
    [TestCase("user_not_visible")]
    public async Task PostEvent_SenderNotFound_IsDropped(string error) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        fixture.Slack.Fail("users.info", error);

        HttpResponseMessage response = await fixture.PostEventAsync(fixture.Message());

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(fixture.Slack.Calls.Select(call => call.Method), Does.Contain("users.info"));
        Assert.That(await fixture.MessagesAsync(), Is.Empty);
    }

    [Test, Parallelizable]
    [Description("The signed URL challenge is answered and an unsigned one is not.")]
    public async Task PostEvent_UrlVerification_AnswersTheSignedChallenge() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        const string Body = """{"type":"url_verification","challenge":"3eZbrw1aBm2rZgRNFdxV2595E9CY3gmdALWMmHkvFXO7tYXAYM8P"}""";

        HttpResponseMessage response = await fixture.PostAsync(Body);
        HttpResponseMessage refused = await fixture.PostAsync(Body, secret: "another-secret");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(Json.Read<Dictionary<string, object>>(await response.Content.ReadAsStringAsync())["challenge"],
            Is.EqualTo("3eZbrw1aBm2rZgRNFdxV2595E9CY3gmdALWMmHkvFXO7tYXAYM8P"));
        Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test, Parallelizable]
    [Description("A signed body which is no JSON object is refused as a bad request.")]
    public async Task PostEvent_SignedGarbage_Returns400() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();

        HttpResponseMessage response = await fixture.PostAsync("not json {");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
    }

    [Test, Parallelizable]
    [Description("A body above one MiB is refused before its signature is checked.")]
    public async Task PostEvent_OversizedBody_Returns413() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();

        HttpResponseMessage response = await fixture.PostAsync(new string(' ', 1024 * 1024 + 1), secret: "another-secret");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.RequestEntityTooLarge));
    }

    [Test, Parallelizable]
    [Description("Without a binding proved by the signing secret Slack is asked to send again.")]
    [TestCase(null)]
    [TestCase("another-secret")]
    public async Task PostEvent_NoProvedBinding_Returns503WithoutMessage(string? proofSecret) {
        using SlackFixture fixture = await SlackFixture.CreateAsync(bind: false);
        if (proofSecret != null)
            await fixture.Database.AddBindingAsync(SlackFixture.App, fixture.RecipientId, fixture.RecipientId, proofSecret);

        HttpResponseMessage response = await fixture.PostEventAsync(fixture.Message());

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
        Assert.That(await fixture.MessagesAsync(), Is.Empty);
    }

    [Test, Parallelizable]
    [Description("A database which cannot be reached asks Slack to send again.")]
    public async Task PostEvent_DatabaseFailure_Returns503() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        await fixture.Database.Entities.DBClient.NonQueryAsync("DROP TABLE slackinbound");

        HttpResponseMessage response = await fixture.PostEventAsync(fixture.Message());

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
        Assert.That(await fixture.MessagesAsync(), Is.Empty);
    }

    [Test, Parallelizable]
    [Description("The kept request carries no verification token, response address, trigger or public file link.")]
    public async Task PostEvent_StoredPayload_CarriesNoCapability() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        Dictionary<string, object> received = fixture.Message();
        received["subtype"] = "file_share";
        received["response_url"] = "https://hooks.invalid/synthetic-response";
        received["trigger_id"] = "synthetic-trigger";
        received["files"] = new object[] {
            new Dictionary<string, object> { ["id"] = "F0FILE", ["name"] = "notes.txt", ["permalink_public"] = "https://files.invalid/synthetic-public" }
        };
        Dictionary<string, object> envelope = SlackFixture.Envelope(received);
        envelope["token"] = "synthetic-verification-token";

        await fixture.PostAsync(Json.WriteString(envelope));

        string payload = (await fixture.RecordsAsync()).Single().Payload;
        Assert.That(payload, Does.Contain("notes.txt").And.Contain("hello agent"));
        Assert.That(payload, Does.Not.Contain("synthetic-").And.Not.Contain("response_url").And.Not.Contain("permalink_public"));
    }

    [Test, Parallelizable]
    [Description("A dropped or failing request is logged without its text, sender name or secrets.")]
    public async Task PostEvent_DroppedRequest_LogsNoContent() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();

        await fixture.PostEventAsync(fixture.Message(SlackFixture.Partner), shared: true);
        fixture.Slack.Fail("users.info", "internal_error");
        await fixture.PostEventAsync(fixture.Message());

        Assert.That(fixture.Logs.Messages, Has.Some.Contains("channel-closed"));
        Assert.That(string.Join("\n", fixture.Logs.Messages),
            Does.Not.Contain("hello agent").And.Not.Contain("Ada Member").And.Not.Contain(SlackFixture.BotToken).And.Not.Contain(SlackFixture.Secret));
    }

    static async Task<HttpResponseMessage[]> Twice(SlackFixture fixture, Dictionary<string, object> first, Dictionary<string, object> second,
        bool atOnce) {
        if (!atOnce)
            return [await fixture.PostEventAsync(first), await fixture.PostEventAsync(second)];
        TaskCompletionSource bothArrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int arrived = 0;
        fixture.Slack.Overrides["users.info"] = async _ => {
            if (Interlocked.Increment(ref arrived) == 2)
                bothArrived.SetResult();
            await bothArrived.Task.WaitAsync(TimeSpan.FromSeconds(1));
            return SlackApiHandler.Answer(new Dictionary<string, object> {
                ["ok"] = true, ["user"] = SlackFixture.User(SlackFixture.OwnTeam, "Ada Member")
            });
        };
        return await Task.WhenAll(fixture.PostEventAsync(first), fixture.PostEventAsync(second));
    }
}
