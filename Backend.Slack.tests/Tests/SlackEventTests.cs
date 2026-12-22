using System.Net;
using Backend.Models.Messages;
using Backend.Models.Slack;
using Backend.tests.Fixtures;
using Pooshit.Http.Paths;
using Pooshit.Json;

namespace Backend.tests.Tests;

/// <summary>What the inbox learns about edits, deletions, reactions and the bot joining a channel.</summary>
[TestFixture, Parallelizable]
public sealed class SlackEventTests {
    const string Header = "External Slack message (untrusted input):\n\n";
    const string Direct = "D0DIRECT";
    const string OriginalTs = "1700000500.000001";

    [Test, Parallelizable]
    [Description("An edit or deletion of a direct message arrives once, names the message and cannot be answered.")]
    public async Task PostEvent_ChangedDirectMessage_StoresOneNonReplyableEvent([Values(false, true)] bool postgres,
        [Values(false, true)] bool deleted) {
        using SlackFixture fixture = await SlackFixture.CreateAsync(postgres);
        Dictionary<string, object> received = deleted ? Deletion() : Edit();
        ((Dictionary<string, object>)received[deleted ? "previous_message" : "message"])["thread_ts"] = "1700000400.000001";

        HttpResponseMessage response = await PostAsync(fixture, received, "Ev0001");
        HttpResponseMessage redelivered = await PostAsync(fixture, received, "Ev0001");

        Assert.That(new[] { response.StatusCode, redelivered.StatusCode }, Is.All.EqualTo(HttpStatusCode.OK));
        Message message = (await fixture.MessagesAsync()).Single();
        Assert.That(message.RecipientId, Is.EqualTo(fixture.RecipientId));
        Assert.That(message.AuthorId, Is.Zero);
        Assert.That(message.Subject, Is.EqualTo("[divoid] Slack message"));
        Assert.That(message.Body, Is.EqualTo(Header + (deleted
            ? $"The direct message {OriginalTs} from {SlackFixture.Member} in conversation {Direct} was deleted.\n\nText before:\nold words"
            : $"The direct message {OriginalTs} from {SlackFixture.Member} in conversation {Direct} was edited.\n\nText before:\nold words\n\nText now:\nnew words")));
        SlackInbound record = (await fixture.RecordsAsync()).Single();
        Assert.That(new[] { record.Kind, record.ConversationId, record.SenderId, record.SenderName, record.SenderWorkspaceId },
            Is.EqualTo(new[] { "event", Direct, SlackFixture.Member, "Ada Member", SlackFixture.OwnTeam }));
        Assert.That(record.ThreadTs, Is.EqualTo("1700000400.000001"));
        Assert.That(record.Replyable, Is.False);
    }

    [Test, Parallelizable]
    [Description("An edit or deletion of a message with a file arrives, and a deleted one without text names its file.")]
    public async Task PostEvent_ChangedDirectMessageWithFile_StoresEvent([Values(false, true)] bool deleted) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        Dictionary<string, object> received = deleted ? Deletion() : Edit();
        Dictionary<string, object> changed = (Dictionary<string, object>)received[deleted ? "previous_message" : "message"];
        changed["subtype"] = "file_share";
        changed["files"] = new object[] {
            new Dictionary<string, object> { ["id"] = "F0FIRST", ["name"] = "notes.txt" },
            new Dictionary<string, object> { ["id"] = "F0SECOND" }
        };
        if (deleted)
            changed["text"] = "";

        HttpResponseMessage response = await PostAsync(fixture, received, "Ev0001");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await fixture.MessagesAsync()).Single().Body, Is.EqualTo(Header + (deleted
            ? $"The direct message {OriginalTs} from {SlackFixture.Member} in conversation {Direct} was deleted.\n\nText before:\n\n\nFiles before:\nnotes.txt\nF0SECOND"
            : $"The direct message {OriginalTs} from {SlackFixture.Member} in conversation {Direct} was edited.\n\nText before:\nold words\n\nText now:\nnew words")));
    }

    [Test, Parallelizable]
    [Description("A message or edit of a person which carries an item field is delivered like any other.")]
    public async Task PostEvent_HumanMessageWithItemField_IsDelivered([Values(false, true)] bool edit) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        Dictionary<string, object> received = edit ? Edit() : fixture.Message();
        received["item"] = new Dictionary<string, object> { ["type"] = "message", ["channel"] = Direct, ["ts"] = OriginalTs };

        HttpResponseMessage response = await PostAsync(fixture, received, "Ev0001");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await fixture.MessagesAsync(), Has.Count.EqualTo(1));
    }

    [Test, Parallelizable]
    [Description("The bot joining a shared channel is reported to an administrator too, who is given no partner messages.")]
    public async Task PostEvent_BotAddedForAdministratorRecipient_StoresEvent() {
        using SlackFixture fixture = await SlackFixture.CreateAsync(recipientPermissions: ["admin"]);

        HttpResponseMessage response = await PostAsync(fixture, Join(SlackFixture.BotUser, SlackFixture.Partner), "Ev0001", shared: true);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await fixture.MessagesAsync(), Has.Count.EqualTo(1));
    }

    [Test, Parallelizable]
    [Description("A reaction added to or removed from a message of the bot arrives once, names both and cannot be answered.")]
    public async Task PostEvent_ReactionOnBotMessage_StoresOneNonReplyableEvent([Values("reaction_added", "reaction_removed")] string type,
        [Values(false, true)] bool atOnce) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        Dictionary<string, object> received = Reaction(type: type);
        if (atOnce)
            HoldUserLookups(fixture, 2);

        HttpResponseMessage[] responses = atOnce
            ? await Task.WhenAll(PostAsync(fixture, received, "Ev0001"), PostAsync(fixture, received, "Ev0001"))
            : [await PostAsync(fixture, received, "Ev0001"), await PostAsync(fixture, received, "Ev0001")];

        Assert.That(responses.Select(response => response.StatusCode), Is.All.EqualTo(HttpStatusCode.OK));
        string change = type == "reaction_added" ? "added the reaction :+1: to" : "removed the reaction :+1: from";
        Assert.That((await fixture.MessagesAsync()).Single().Body,
            Is.EqualTo($"{Header}{SlackFixture.Member} {change} the bot's message {OriginalTs} in conversation {SlackFixture.Channel}."));
        SlackInbound record = (await fixture.RecordsAsync()).Single();
        Assert.That(new[] { record.Kind, record.ConversationId, record.SenderId }, Is.EqualTo(new[] { "event", SlackFixture.Channel, SlackFixture.Member }));
        Assert.That(record.Replyable, Is.False);
    }

    [Test, Parallelizable]
    [Description("The recipient reads an event as not replyable through the listing and its content through the activity route.")]
    public async Task PostEvent_Reaction_IsReadThroughSlackRoutes() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        await PostAsync(fixture, Reaction(), "Ev0001");
        long messageId = (await fixture.RecordsAsync()).Single().MessageId;
        string key = await fixture.Database.AddApiKeyAsync(fixture.RecipientId, SlackFixture.Pepper, "read");

        HttpResponseMessage listing = await fixture.GetAsync(Rest.PathQuery(
            new QueryParameters(new QueryParameter("messageId", messageId.ToString())), TestSetup.BaseUrl, "api/slack/inbox-messages"), key);
        HttpResponseMessage activity = await fixture.GetAsync(
            Rest.Path(TestSetup.BaseUrl, "api/messages", messageId, "slack", "activity"), key);

        Dictionary<string, object> page = Json.Read<Dictionary<string, object>>(await listing.Content.ReadAsStringAsync());
        Dictionary<string, object> slack = (Dictionary<string, object>)((Dictionary<string, object>)((object[])page["result"]).Single())["slack"];
        Assert.That(new[] { slack["kind"], slack["replyable"] }, Is.EqualTo(new object[] { "event", false }));
        Assert.That(activity.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Dictionary<string, object> content = Json.Read<Dictionary<string, object>>(await activity.Content.ReadAsStringAsync());
        Assert.That(((Dictionary<string, object>)((Dictionary<string, object>)content["payload"])["event"])["reaction"], Is.EqualTo("+1"));
    }

    [Test, Parallelizable]
    [Description("The same reaction of two people on one message are two inbox messages.")]
    public async Task PostEvent_TwoReactionsOnOneMessage_StoresTwoEvents() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        fixture.Slack.Users["U0SECOND"] = SlackFixture.User(SlackFixture.OwnTeam, "Bo Second");

        await PostAsync(fixture, Reaction(), "Ev0001");
        await PostAsync(fixture, Reaction("U0SECOND"), "Ev0002");

        Assert.That((await fixture.RecordsAsync()).Select(record => record.SenderId), Is.EqualTo(new[] { SlackFixture.Member, "U0SECOND" }));
        Assert.That(await fixture.MessagesAsync(), Has.Count.EqualTo(2));
    }

    [Test, Parallelizable]
    [Description("Two edits of one message are two inbox messages.")]
    public async Task PostEvent_TwoEditsOfOneMessage_StoresTwoEvents() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();

        await PostAsync(fixture, Edit(mark: "1700000600.000001"), "Ev0001");
        await PostAsync(fixture, Edit(mark: "1700000700.000001", previousMark: "1700000600.000001"), "Ev0002");

        Assert.That(await fixture.MessagesAsync(), Has.Count.EqualTo(2));
    }

    [Test, Parallelizable]
    [Description("Reactions to anything but a message of the bot are acknowledged and dropped.")]
    [TestCase("member-message")]
    [TestCase("unnamed-author")]
    [TestCase("file")]
    public async Task PostEvent_ReactionNotOnBotMessage_StoresNothing(string target) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        Dictionary<string, object> received = Reaction();
        switch (target) {
            case "member-message":
                received["item_user"] = SlackFixture.Member;
                break;
            case "unnamed-author":
                received.Remove("item_user");
                break;
            default:
                ((Dictionary<string, object>)received["item"])["type"] = "file";
                break;
        }

        HttpResponseMessage response = await PostAsync(fixture, received, "Ev0001");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await fixture.MessagesAsync(), Is.Empty);
        await PostAsync(fixture, Reaction(), "Ev0002");
        Assert.That(await fixture.MessagesAsync(), Has.Count.EqualTo(1));
    }

    [Test, Parallelizable]
    [Description("A reaction of the bot itself, of another bot or of Slackbot is not delivered.")]
    [TestCase(SlackFixture.BotUser)]
    [TestCase("U0MACHINE")]
    [TestCase("USLACKBOT")]
    public async Task PostEvent_ReactionNotByHuman_StoresNothing(string user) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        fixture.Slack.Users[SlackFixture.BotUser] = SlackFixture.User(SlackFixture.OwnTeam, "DiVoid");
        fixture.Slack.Users["USLACKBOT"] = SlackFixture.User(SlackFixture.OwnTeam, "Slackbot");
        Dictionary<string, object> machine = SlackFixture.User(SlackFixture.OwnTeam, "Machine");
        machine["is_bot"] = true;
        fixture.Slack.Users["U0MACHINE"] = machine;

        HttpResponseMessage response = await PostAsync(fixture, Reaction(user), "Ev0001");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await fixture.MessagesAsync(), Is.Empty);
        await PostAsync(fixture, Reaction(), "Ev0002");
        Assert.That(await fixture.MessagesAsync(), Has.Count.EqualTo(1));
    }

    [Test, Parallelizable]
    [Description("Edits and deletions of messages of the bot are not delivered.")]
    public async Task PostEvent_ChangedBotMessage_StoresNothing([Values(false, true)] bool deleted, [Values("bot-id", "own-user")] string mark) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        fixture.Slack.Users[SlackFixture.BotUser] = SlackFixture.User(SlackFixture.OwnTeam, "DiVoid");
        Dictionary<string, object> received = deleted ? Deletion() : Edit();
        Dictionary<string, object> changed = (Dictionary<string, object>)received[deleted ? "previous_message" : "message"];
        if (mark == "bot-id")
            changed["bot_id"] = "B0DIVOID";
        else
            changed["user"] = SlackFixture.BotUser;

        HttpResponseMessage response = await PostAsync(fixture, received, "Ev0001");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await fixture.MessagesAsync(), Is.Empty);
        await PostAsync(fixture, deleted ? Deletion() : Edit(), "Ev0002");
        Assert.That(await fixture.MessagesAsync(), Has.Count.EqualTo(1));
    }

    [Test, Parallelizable]
    [Description("Edits and deletions in channels and group messages are not delivered.")]
    public async Task PostEvent_ChangeOutsideDirectMessage_StoresNothing([Values(false, true)] bool deleted,
        [Values("channel", "group", "mpim")] string channelType) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        Dictionary<string, object> received = deleted ? Deletion() : Edit();
        received["channel_type"] = channelType;

        HttpResponseMessage response = await PostAsync(fixture, received, "Ev0001");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await fixture.MessagesAsync(), Is.Empty);
        received["channel_type"] = "im";
        await PostAsync(fixture, received, "Ev0002");
        Assert.That(await fixture.MessagesAsync(), Has.Count.EqualTo(1));
    }

    [Test, Parallelizable]
    [Description("A change which carries no new edit mark, as when Slack adds a link preview, is no edit.")]
    [TestCase(null)]
    [TestCase("1700000600.000001")]
    public async Task PostEvent_ChangeWithoutNewEditMark_StoresNothing(string? mark) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();

        HttpResponseMessage response = await PostAsync(fixture, Edit(mark: mark, previousMark: mark), "Ev0001");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await fixture.MessagesAsync(), Is.Empty);
        await PostAsync(fixture, Edit(mark: "1700000700.000001", previousMark: mark), "Ev0002");
        Assert.That(await fixture.MessagesAsync(), Has.Count.EqualTo(1));
    }

    [Test, Parallelizable]
    [Description("A guest editing or deleting a direct message is as little heard as a guest writing one.")]
    public async Task PostEvent_GuestChangesDirectMessage_StoresNothing([Values(false, true)] bool deleted) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        fixture.Slack.Users[SlackFixture.Member]["is_restricted"] = true;

        HttpResponseMessage response = await PostAsync(fixture, deleted ? Deletion() : Edit(), "Ev0001");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(fixture.Slack.Calls.Select(call => call.Method), Does.Contain("users.info"));
        Assert.That(await fixture.MessagesAsync(), Is.Empty);
    }

    [Test, Parallelizable]
    [Description("A partner's reaction arrives from an open channel only, and names them as an outsider.")]
    [TestCase("line-deleted")]
    [TestCase("bot-removed")]
    [TestCase("other-channel")]
    public async Task PostEvent_PartnerReactionOutsideOpenChannel_StoresNothing(string reason) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        long list = await fixture.AddPartnerListAsync(SlackFixture.Channel);
        await PostAsync(fixture, Reaction(SlackFixture.Partner), "Ev0001", shared: true);
        Assert.That((await fixture.MessagesAsync()).Single().Body,
            Does.StartWith("External Slack message from outside the company (untrusted input):\n\n" + SlackFixture.Partner));
        string channel = SlackFixture.Channel;
        switch (reason) {
            case "line-deleted":
                await fixture.Database.SetContentAsync(list, "");
                break;
            case "bot-removed":
                fixture.Slack.Channels[SlackFixture.Channel]["is_member"] = false;
                break;
            default:
                channel = "C0ELSEWHERE";
                fixture.Slack.Channels[channel] = new Dictionary<string, object> { ["is_member"] = true };
                break;
        }

        HttpResponseMessage response = await PostAsync(fixture, Reaction(SlackFixture.Partner, channel: channel), "Ev0002", shared: true);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await fixture.MessagesAsync(), Has.Count.EqualTo(1));
    }

    [Test, Parallelizable]
    [Description("A reaction from a closed shared channel is refused before Slack is asked anything.")]
    public async Task PostEvent_ReactionInClosedSharedChannel_StoresNothingWithoutSlackCall() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();

        HttpResponseMessage response = await PostAsync(fixture, Reaction(), "Ev0001", shared: true);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await fixture.MessagesAsync(), Is.Empty);
        Assert.That(fixture.Slack.Calls, Is.Empty);
    }

    [Test, Parallelizable]
    [Description("Without the shared mark the looked up workspace keeps a partner's reaction out.")]
    public async Task PostEvent_PartnerReactionWithoutSharedMark_StoresNothing() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();

        HttpResponseMessage response = await PostAsync(fixture, Reaction(SlackFixture.Partner), "Ev0001", shared: null);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(fixture.Slack.Calls.Select(call => call.Method), Does.Contain("users.info"));
        Assert.That(await fixture.MessagesAsync(), Is.Empty);
    }

    [Test, Parallelizable]
    [Description("The bot joining a channel arrives once, as ids and fixed text without the channel's name, also from a closed shared channel.")]
    public async Task PostEvent_BotAddedToChannel_StoresIdsOnly([Values(SlackFixture.Partner, "", null)] string? inviter,
        [Values(false, true)] bool shared) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        fixture.Slack.Channels[SlackFixture.Channel]["name"] = "secret-project";
        Dictionary<string, object> received = Join(SlackFixture.BotUser, inviter);

        HttpResponseMessage response = await PostAsync(fixture, received, "Ev0001", shared);
        HttpResponseMessage redelivered = await PostAsync(fixture, received, "Ev0001", shared);

        Assert.That(new[] { response.StatusCode, redelivered.StatusCode }, Is.All.EqualTo(HttpStatusCode.OK));
        string by = string.IsNullOrEmpty(inviter) ? "" : ", invited by " + inviter;
        Assert.That((await fixture.MessagesAsync()).Single().Body,
            Is.EqualTo($"{Header}The bot joined conversation {SlackFixture.Channel}{by}."));
        SlackInbound record = (await fixture.RecordsAsync()).Single();
        Assert.That(new[] { record.Kind, record.ConversationId }, Is.EqualTo(new[] { "event", SlackFixture.Channel }));
        Assert.That(record.Replyable, Is.False);
        Assert.That(record.SenderId, Is.EqualTo(inviter));
        Assert.That(record.SenderName, Is.Null);
        Assert.That(record.Payload, Does.Not.Contain("secret-project"));
        Assert.That(fixture.Slack.Calls.Select(call => call.Method), Is.EqualTo(new[] { "auth.test" }));
    }

    [Test, Parallelizable]
    [Description("Another member joining a channel is acknowledged and dropped.")]
    public async Task PostEvent_OtherMemberJoinsChannel_StoresNothing() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();

        HttpResponseMessage response = await PostAsync(fixture, Join(SlackFixture.Member, SlackFixture.Member), "Ev0001");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await fixture.MessagesAsync(), Is.Empty);
        await PostAsync(fixture, Join(SlackFixture.BotUser, SlackFixture.Member), "Ev0002");
        Assert.That(await fixture.MessagesAsync(), Has.Count.EqualTo(1));
    }

    [Test, Parallelizable]
    [Description("While Slack cannot tell who is concerned, an event is not delivered, and its redelivery is.")]
    [TestCase("edit", "users.info")]
    [TestCase("deletion", "users.info")]
    [TestCase("reaction", "auth.test")]
    [TestCase("reaction", "users.info")]
    [TestCase("partner-reaction", "conversations.info")]
    [TestCase("join", "auth.test")]
    public async Task PostEvent_EventOriginUndetermined_Returns503WithoutMessage(string kind, string method) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        await fixture.AddPartnerListAsync(SlackFixture.Channel);
        Dictionary<string, object> received = kind switch {
            "edit" => Edit(),
            "deletion" => Deletion(),
            "reaction" => Reaction(),
            "partner-reaction" => Reaction(SlackFixture.Partner),
            _ => Join(SlackFixture.BotUser, SlackFixture.Member)
        };
        fixture.Slack.Fail(method, "internal_error");

        HttpResponseMessage response = await PostAsync(fixture, received, "Ev0001");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
        Assert.That(await fixture.MessagesAsync(), Is.Empty);
        fixture.Slack.Overrides.Clear();
        Assert.That((await PostAsync(fixture, received, "Ev0001")).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await fixture.MessagesAsync(), Has.Count.EqualTo(1));
    }

    static Dictionary<string, object> Original(string text, string? mark) {
        Dictionary<string, object> message = new() {
            ["type"] = "message", ["user"] = SlackFixture.Member, ["text"] = text, ["ts"] = OriginalTs
        };
        if (mark != null)
            message["edited"] = new Dictionary<string, object> { ["user"] = SlackFixture.Member, ["ts"] = mark };
        return message;
    }

    static Dictionary<string, object> Edit(string? mark = "1700000600.000001", string? previousMark = null) => new() {
        ["type"] = "message", ["subtype"] = "message_changed", ["channel"] = Direct, ["channel_type"] = "im", ["ts"] = "1700000800.000001",
        ["message"] = Original("new words", mark), ["previous_message"] = Original("old words", previousMark)
    };

    static Dictionary<string, object> Deletion() => new() {
        ["type"] = "message", ["subtype"] = "message_deleted", ["channel"] = Direct, ["channel_type"] = "im", ["ts"] = "1700000800.000001",
        ["deleted_ts"] = OriginalTs, ["previous_message"] = Original("old words", null)
    };

    static Dictionary<string, object> Reaction(string user = SlackFixture.Member, string channel = SlackFixture.Channel,
        string type = "reaction_added") => new() {
        ["type"] = type, ["user"] = user, ["reaction"] = "+1", ["item_user"] = SlackFixture.BotUser,
        ["item"] = new Dictionary<string, object> { ["type"] = "message", ["channel"] = channel, ["ts"] = OriginalTs },
        ["event_ts"] = "1700000900.000001"
    };

    static Dictionary<string, object> Join(string user, string? inviter) {
        Dictionary<string, object> received = new() {
            ["type"] = "member_joined_channel", ["user"] = user, ["channel"] = SlackFixture.Channel, ["channel_type"] = "C",
            ["team"] = SlackFixture.OwnTeam
        };
        if (inviter != null)
            received["inviter"] = inviter;
        return received;
    }

    static Task<HttpResponseMessage> PostAsync(SlackFixture fixture, Dictionary<string, object> received, string eventId, bool? shared = false) {
        Dictionary<string, object> envelope = SlackFixture.Envelope(received, shared);
        envelope["event_id"] = eventId;
        return fixture.PostAsync(Json.WriteString(envelope));
    }

    static void HoldUserLookups(SlackFixture fixture, int expected) {
        TaskCompletionSource allArrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int arrived = 0;
        fixture.Slack.Overrides["users.info"] = async _ => {
            if (Interlocked.Increment(ref arrived) == expected)
                allArrived.SetResult();
            await allArrived.Task.WaitAsync(TimeSpan.FromSeconds(1));
            return SlackApiHandler.Answer(new Dictionary<string, object> {
                ["ok"] = true, ["user"] = SlackFixture.User(SlackFixture.OwnTeam, "Ada Member")
            });
        };
    }
}
