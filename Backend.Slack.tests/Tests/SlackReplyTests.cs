using System.Diagnostics;
using System.Net;
using System.Text;
using Backend.Models.Messages;
using Backend.Models.Slack;
using Backend.tests.Fixtures;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Pooshit.Http.Paths;
using Pooshit.Json;

namespace Backend.tests.Tests;

/// <summary>How a reply reaches the Slack conversation of the answered message.</summary>
[TestFixture, Parallelizable]
public sealed class SlackReplyTests {
    const string Reply = "3f2b8c54-6a1e-4d9b-9c3f-0a7d5e1b2c4d";
    const string Thread = "1699999999.000001";

    static async Task<string> Key(SlackFixture fixture) =>
        await fixture.Database.AddApiKeyAsync(fixture.RecipientId, SlackFixture.Pepper, "read", "write");

    static string RepliesOf(long messageId) => Rest.Path(TestSetup.BaseUrl, "api/messages", messageId, "replies");

    static string ReplyOf(long messageId, string replyId = Reply) => Rest.Path(TestSetup.BaseUrl, "api/messages", messageId, "replies", replyId);

    static StringContent Body(Dictionary<string, object> fields) => new(Json.WriteString(fields), Encoding.UTF8, "application/json");

    static Dictionary<string, object> Payload(string text = "answer", string replyId = Reply) =>
        new() { ["replyId"] = replyId, ["body"] = text };

    static object[] Mentions(params (string Id, string Name)[] mentions) =>
        mentions.Select(mention => (object)new Dictionary<string, object> { ["id"] = mention.Id, ["name"] = mention.Name }).ToArray();

    static Task<HttpResponseMessage> Send(SlackFixture fixture, long messageId, string key, Dictionary<string, object>? payload = null) =>
        fixture.SendAsync(HttpMethod.Post, RepliesOf(messageId), key, Body(payload ?? Payload()));

    static async Task<Dictionary<string, object>> Read(HttpResponseMessage response) =>
        Json.Read<Dictionary<string, object>>(await response.Content.ReadAsStringAsync());

    static Dictionary<string, object> Posted(SlackFixture fixture) => Json.Read<Dictionary<string, object>>(fixture.Slack.Posts.Single());

    static HttpContent Form() {
        MultipartFormDataContent form = new();
        form.Add(new StringContent("""{"name":"a.txt","contentType":"text/plain","size":5,"sha256":"digest"}""", Encoding.UTF8, "application/json"), "metadata");
        form.Add(new ByteArrayContent("bytes"u8.ToArray()), "file", "a.txt");
        return form;
    }

    [Test, Parallelizable]
    [Description("The reply goes into the conversation of the message, into its thread in channels, flat in direct and group messages outside a thread.")]
    [TestCase("D0DIRECT", "message", "im", false, false, false, TestName = "PostReply_DirectMessage_PostsFlat")]
    [TestCase("D0DIRECT", "message", "im", true, false, true, TestName = "PostReply_DirectMessageInThread_PostsIntoThread")]
    [TestCase("G0GROUP", "message", "mpim", false, false, false, TestName = "PostReply_GroupMessage_PostsFlat")]
    [TestCase("C0OPEN", "message", "channel", false, true, false, TestName = "PostReply_PublicChannelMessage_PostsIntoItsThread")]
    [TestCase("G0PRIVATE", "message", "group", false, true, false, TestName = "PostReply_PrivateChannelMessage_PostsIntoItsThread")]
    [TestCase("C0OPEN", "message", "channel", true, false, true, TestName = "PostReply_ChannelMessageInThread_PostsIntoThread")]
    [TestCase("C0OPEN", "app_mention", null, false, true, false, TestName = "PostReply_ChannelMention_PostsIntoItsThread")]
    [TestCase("C0OPEN", "app_mention", null, true, false, true, TestName = "PostReply_MentionInThread_PostsIntoThread")]
    public async Task PostReply_Message_PostsByTheThreadRule(string channel, string type, string? channelType, bool inThread,
        bool underMessage, bool underThread) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        Dictionary<string, object> received = fixture.Message(channel: channel, type: type);
        if (channelType != null)
            received["channel_type"] = channelType;
        if (inThread)
            received["thread_ts"] = Thread;
        long messageId = await fixture.DeliverAsync(received);

        HttpResponseMessage response = await Send(fixture, messageId, await Key(fixture));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
        Dictionary<string, object> posted = Posted(fixture);
        Assert.That(posted["channel"], Is.EqualTo(channel));
        Assert.That(posted.GetValueOrDefault("thread_ts"), Is.EqualTo(underThread ? Thread : underMessage ? received["ts"] : null));
        Assert.That(fixture.Slack.Calls.Count(call => call.Method == "conversations.info"),
            Is.EqualTo(channelType == null && !inThread ? 1 : 0));
        Assert.That(fixture.Slack.Calls.Single(call => call.Method == "chat.postMessage").Authorization, Is.EqualTo("Bearer " + SlackFixture.BotToken));
    }

    [Test, Parallelizable]
    [Description("A mention does not say what the conversation is, so a group message is asked for and answered flat.")]
    public async Task PostReply_MentionInGroupMessage_PostsFlat() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        fixture.Slack.Channels["G0GROUP"] = new Dictionary<string, object> { ["is_member"] = true, ["is_mpim"] = true };
        long messageId = await fixture.DeliverAsync(fixture.Message(channel: "G0GROUP", type: "app_mention"));

        HttpResponseMessage response = await Send(fixture, messageId, await Key(fixture));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(Posted(fixture).ContainsKey("thread_ts"), Is.False);
    }

    [Test, Parallelizable]
    [Description("When Slack does not describe the conversation nothing is sent or claimed and the UUID stays usable.")]
    public async Task PostReply_ConversationUndescribed_SendsNothingAndKeepsTheId() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        long messageId = await fixture.DeliverAsync(fixture.Message(type: "app_mention"));
        string key = await Key(fixture);
        fixture.Slack.Fail("conversations.info", "missing_scope");

        HttpResponseMessage refused = await Send(fixture, messageId, key);

        Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.BadGateway));
        Dictionary<string, object> error = await Read(refused);
        Assert.That(new[] { error["code"], error["slackCode"] }, Is.EqualTo(new object[] { "reply_unavailable", "missing_scope" }));
        Assert.That(fixture.Slack.Posts, Is.Empty);
        Assert.That(await fixture.DeliveriesAsync(), Is.Empty);
        fixture.Slack.Overrides.Clear();
        Assert.That((await Send(fixture, messageId, key)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    [Test, Parallelizable]
    [Description("A repeated UUID returns the stored receipt without sending, and another payload under it is refused.")]
    public async Task PostReply_RepeatedId_ReturnsStoredReceiptWithoutSending([Values(false, true)] bool postgres) {
        using SlackFixture fixture = await SlackFixture.CreateAsync(postgres);
        long messageId = await fixture.DeliverAsync(fixture.Message(type: "app_mention"));
        string key = await Key(fixture);

        Dictionary<string, object> first = await Read(await Send(fixture, messageId, key));
        int lookups = fixture.Slack.Calls.Length;
        HttpResponseMessage repeated = await Send(fixture, messageId, key);
        HttpResponseMessage otherText = await Send(fixture, messageId, key, Payload("another answer"));
        HttpResponseMessage status = await fixture.GetAsync(ReplyOf(messageId), key);
        HttpResponseMessage unknown = await fixture.GetAsync(ReplyOf(messageId, Guid.NewGuid().ToString("D")), key);

        Assert.That(new[] { first["transport"], first["state"], first["replyId"], first["outboundActivityId"], first["messageId"] },
            Is.EqualTo(new object[] { "slack", "sent", Reply, SlackApiHandler.PostedTs, messageId }));
        Assert.That(await Read(repeated), Is.EqualTo(first));
        Assert.That(await Read(status), Is.EqualTo(first));
        Assert.That(otherText.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        Assert.That((await Read(otherText))["code"], Is.EqualTo("reply_conflict"));
        Assert.That(unknown.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(fixture.Slack.Posts, Has.Length.EqualTo(1));
        Assert.That(fixture.Slack.Calls.Length, Is.EqualTo(lookups));
    }

    [Test, Parallelizable]
    [Description("Each UUID of a message is its own send.")]
    public async Task PostReply_SecondId_SendsAgain() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        long messageId = await fixture.DeliverAsync(fixture.Message());
        string key = await Key(fixture);

        await Send(fixture, messageId, key);
        await Send(fixture, messageId, key, Payload("more", Guid.NewGuid().ToString("D")));

        Assert.That(fixture.Slack.Posts, Has.Length.EqualTo(2));
    }

    [Test, Parallelizable]
    [Description("Two requests with one UUID at once post one message.")]
    public async Task PostReply_SameIdAtOnce_PostsOnce([Values(false, true)] bool postgres) {
        using SlackFixture fixture = await SlackFixture.CreateAsync(postgres);
        long messageId = await fixture.DeliverAsync(fixture.Message());
        string key = await Key(fixture);

        HttpResponseMessage[] responses = await Task.WhenAll(Send(fixture, messageId, key), Send(fixture, messageId, key));

        Assert.That(fixture.Slack.Posts, Has.Length.EqualTo(1));
        HttpStatusCode[] statuses = responses.Select(response => response.StatusCode).ToArray();
        Assert.That(statuses, Has.Some.EqualTo(HttpStatusCode.OK));
        Assert.That(statuses, Has.All.EqualTo(HttpStatusCode.OK).Or.EqualTo(HttpStatusCode.Conflict));
    }

    [Test, Parallelizable]
    [Description("The same text under a used UUID which notifies another user is another payload and is refused.")]
    public async Task PostReply_ChangedMentionUnderUsedId_IsRefused() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        long messageId = await fixture.DeliverAsync(fixture.Message());
        string key = await Key(fixture);
        Dictionary<string, object> payload = Payload("<at>Ada</at>");
        payload["mentions"] = Mentions((SlackFixture.Member, "Ada"));
        Assert.That((await Send(fixture, messageId, key, payload)).StatusCode, Is.EqualTo(HttpStatusCode.OK));

        payload["mentions"] = Mentions((SlackFixture.Partner, "Ada"));
        HttpResponseMessage response = await Send(fixture, messageId, key, payload);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), await response.Content.ReadAsStringAsync());
        Assert.That((await Read(response))["code"], Is.EqualTo("reply_conflict"));
        Assert.That(fixture.Slack.Posts, Has.Length.EqualTo(1));
    }

    [Test, Parallelizable]
    [Description("A send which outlives its time limit is unknown and is not sent again.")]
    public async Task PostReply_SlackTimeout_ReportsUnknownAndRefusesResend() {
        SlackDeadlineClock clock = new();
        using SlackFixture fixture = await SlackFixture.CreateAsync(configureServices: services => {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(clock);
        });
        long messageId = await fixture.DeliverAsync(fixture.Message());
        string key = await Key(fixture);
        TaskCompletionSource arrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<HttpResponseMessage> silence = new();
        fixture.Slack.Overrides["chat.postMessage"] = _ => {
            arrived.TrySetResult();
            return silence.Task;
        };

        Task<HttpResponseMessage> pending = Send(fixture, messageId, key);
        await arrived.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.That(clock.Fire(TimeSpan.FromSeconds(15)), Is.EqualTo(1));
        HttpResponseMessage response = await pending.WaitAsync(TimeSpan.FromSeconds(10));
        fixture.Slack.Overrides.Clear();
        HttpResponseMessage resend = await Send(fixture, messageId, key);
        HttpResponseMessage status = await fixture.GetAsync(ReplyOf(messageId), key);
        silence.TrySetCanceled();

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadGateway));
        Assert.That((await Read(response))["code"], Is.EqualTo("reply_outcome_unknown"));
        Assert.That((await Read(status))["state"], Is.EqualTo("unknown"));
        Assert.That(resend.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        Assert.That((await Read(resend))["code"], Is.EqualTo("reply_outcome_unknown"));
        Assert.That(fixture.Slack.Posts, Has.Length.EqualTo(1));
    }

    [Test, Parallelizable]
    [Description("Any answer which does not prove that nothing was posted is unknown and is not sent again.")]
    [TestCase(200, """{"ok":false,"error":"internal_error"}""", "internal_error")]
    [TestCase(200, """{"ok":false,"error":"fatal_error"}""", "fatal_error")]
    [TestCase(200, """{"ok":false,"error":"service_unavailable"}""", "service_unavailable")]
    [TestCase(200, """{"ok":false,"error":"request_timeout"}""", "request_timeout")]
    [TestCase(200, """{"ok":false,"error":"an_invented_error"}""", "an_invented_error")]
    [TestCase(200, """{"ok":false}""", null)]
    [TestCase(200, """{"ok":true}""", null)]
    [TestCase(200, "not json", null)]
    [TestCase(500, """{"ok":false,"error":"not_in_channel"}""", null)]
    [TestCase(403, """{"ok":false,"error":"not_in_channel"}""", null)]
    [TestCase(302, "", null)]
    [TestCase(0, "", null)]
    public async Task PostReply_UnlistedSlackError_ReportsUnknown(int status, string answer, string? code) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        long messageId = await fixture.DeliverAsync(fixture.Message());
        string key = await Key(fixture);
        fixture.Slack.Overrides["chat.postMessage"] = _ => status == 0
            ? throw new HttpRequestException("connection lost")
            : Task.FromResult(new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(answer, Encoding.UTF8, "application/json") });

        HttpResponseMessage response = await Send(fixture, messageId, key);
        fixture.Slack.Overrides.Clear();
        HttpResponseMessage resend = await Send(fixture, messageId, key);
        Dictionary<string, object> receipt = await Read(await fixture.GetAsync(ReplyOf(messageId), key));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadGateway));
        Dictionary<string, object> error = await Read(response);
        Assert.That(error["code"], Is.EqualTo("reply_outcome_unknown"));
        Assert.That(error.GetValueOrDefault("slackCode"), Is.EqualTo(code));
        Assert.That(receipt["state"], Is.EqualTo("unknown"));
        Assert.That(receipt.GetValueOrDefault("slackCode"), Is.EqualTo(code));
        Assert.That(resend.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        Assert.That(fixture.Slack.Posts, Has.Length.EqualTo(1));
    }

    [Test, Parallelizable]
    [Description("A documented rejection is failed with Slack's code and may be retried into the frozen thread.")]
    public async Task PostReply_DocumentedRejection_PermitsExplicitRetry() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        Dictionary<string, object> received = fixture.Message(type: "app_mention");
        long messageId = await fixture.DeliverAsync(received);
        string key = await Key(fixture);
        fixture.Slack.Fail("chat.postMessage", "not_in_channel");

        HttpResponseMessage rejected = await Send(fixture, messageId, key);
        Dictionary<string, object> failed = await Read(await fixture.GetAsync(ReplyOf(messageId), key));
        fixture.Slack.Overrides.Clear();
        fixture.Slack.Fail("conversations.info", "missing_scope");
        Dictionary<string, object> retried = await Read(await Send(fixture, messageId, key));

        Assert.That(rejected.StatusCode, Is.EqualTo(HttpStatusCode.BadGateway));
        Dictionary<string, object> error = await Read(rejected);
        Assert.That(new[] { error["code"], error["slackCode"] }, Is.EqualTo(new object[] { "reply_failed", "not_in_channel" }));
        Assert.That(new[] { failed["state"], failed["slackCode"] }, Is.EqualTo(new object[] { "failed", "not_in_channel" }));
        Assert.That(retried["state"], Is.EqualTo("sent"));
        Assert.That(retried.GetValueOrDefault("slackCode"), Is.Null);
        Assert.That(fixture.Slack.Posts.Select(post => Json.Read<Dictionary<string, object>>(post)["thread_ts"]),
            Is.EqualTo(new[] { received["ts"], received["ts"] }));
    }

    [Test, Parallelizable]
    [Description("A rate limit posts nothing and hands Slack's waiting time to the caller.")]
    public async Task PostReply_RateLimited_Returns429WithRetryAfter() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        long messageId = await fixture.DeliverAsync(fixture.Message());
        string key = await Key(fixture);
        fixture.Slack.Overrides["chat.postMessage"] = _ => {
            HttpResponseMessage limited = new(HttpStatusCode.TooManyRequests);
            limited.Headers.Add("Retry-After", "30");
            return Task.FromResult(limited);
        };

        HttpResponseMessage response = await Send(fixture, messageId, key);
        Assert.That(fixture.Slack.Posts, Has.Length.EqualTo(1));
        fixture.Slack.Overrides.Clear();
        HttpResponseMessage retried = await Send(fixture, messageId, key);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.TooManyRequests));
        Dictionary<string, object> error = await Read(response);
        Assert.That(new[] { error["code"], error["retryAfter"] }, Is.EqualTo(new object[] { "reply_rate_limited", 30L }));
        Assert.That((await Read(retried))["state"], Is.EqualTo("sent"));
    }

    [Test, Parallelizable]
    [Description("A claim without an outcome is shown as sending and after the time limit as unknown, and is never sent again.")]
    [TestCase(0, "sending")]
    [TestCase(16, "unknown")]
    public async Task GetReply_UnfinishedSend_ShowsItsAge(int age, string state) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        long messageId = await fixture.DeliverAsync(fixture.Message());
        string key = await Key(fixture);
        await Send(fixture, messageId, key);
        long? started = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - age;
        await fixture.Database.Entities.Update<SlackDelivery>()
            .Set(row => row.State == DeliveryState.Sending, row => row.AttemptStartedAt == started)
            .Where(row => row.MessageId == messageId).ExecuteAsync();

        Dictionary<string, object> receipt = await Read(await fixture.GetAsync(ReplyOf(messageId), key));
        HttpResponseMessage resend = await Send(fixture, messageId, key);

        Assert.That(receipt["state"], Is.EqualTo(state));
        Assert.That(resend.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        Assert.That(fixture.Slack.Posts, Has.Length.EqualTo(1));
    }

    [Test, Parallelizable]
    [Description("A receipt which cannot be saved after Slack accepted is reported as unknown.")]
    public async Task PostReply_ReceiptNotSaved_ReportsUnknown() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        long messageId = await fixture.DeliverAsync(fixture.Message());
        string key = await Key(fixture);
        fixture.Slack.Overrides["chat.postMessage"] = async _ => {
            await fixture.Database.Entities.DBClient.NonQueryAsync("DROP TABLE slackdelivery");
            return SlackApiHandler.Answer(new Dictionary<string, object> { ["ok"] = true, ["ts"] = SlackApiHandler.PostedTs });
        };

        HttpResponseMessage response = await Send(fixture, messageId, key);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadGateway));
        Assert.That((await Read(response))["code"], Is.EqualTo("reply_outcome_unknown"));
    }

    [Test, Parallelizable]
    [Description("A declared mention becomes the native token in both strings of the posted message.")]
    public async Task PostReply_DeclaredMention_PostsNativeToken() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        long messageId = await fixture.DeliverAsync(fixture.Message());
        Dictionary<string, object> payload = Payload("Hi <at>Ada</at> and <at>Ada</at>, write to team@channel.example <!date^1^x|y>");
        payload["mentions"] = Mentions((SlackFixture.Member, "Ada"));

        HttpResponseMessage response = await Send(fixture, messageId, await Key(fixture), payload);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
        Dictionary<string, object> posted = Posted(fixture);
        string expected = "Hi <@U0MEMBER> and <@U0MEMBER>, write to team@channel.example <!date^1^x|y>";
        Assert.That(posted["text"], Is.EqualTo(expected));
        Dictionary<string, object> block = (Dictionary<string, object>)((object[])posted["blocks"]).Single();
        Assert.That(new[] { block["type"], block["text"] }, Is.EqualTo(new object[] { "markdown", expected }));
    }

    [Test, Parallelizable]
    [Description("Nobody is notified who is not declared: channel-wide, group and undeclared user notifications are refused.")]
    [TestCase("<!channel>", null, null)]
    [TestCase("<!here>", null, null)]
    [TestCase("<!everyone>", null, null)]
    [TestCase("<!here|here>", null, null)]
    [TestCase("<!subteam^S0GROUP>", null, null)]
    [TestCase("<@U0OTHER>", null, null)]
    [TestCase("<@U0OTHER|other>", null, null)]
    [TestCase("<@U0MEMBER> <@U0OTHER> <at>Ada</at>", "U0MEMBER", "Ada")]
    [TestCase("@here", null, null)]
    [TestCase("ping @channel now", null, null)]
    [TestCase("@Everyone", null, null)]
    [TestCase("<at>All</at>", "here", "All")]
    [TestCase("<at>Team</at>", "S0GROUP", "Team")]
    [TestCase("<at>Ada</at>", "U0MEMBER> <!channel", "Ada")]
    [TestCase("<at>Ada</at>", "U0MEMBER\n", "Ada")]
    [TestCase("<at>Bob</at>", "U0MEMBER", "Ada")]
    [TestCase("no tag", "U0MEMBER", "Ada")]
    [TestCase("<at>Ada", "U0MEMBER", "Ada")]
    [TestCase("_@channel_", null, null)]
    [TestCase("__@here__", null, null)]
    [TestCase("@channel_", null, null)]
    [TestCase("_@everyone", null, null)]
    [TestCase("._@here_", null, null)]
    [TestCase("<at id=\"1\">Ada</at>", null, null)]
    [TestCase("<at/>", null, null)]
    public async Task PostReply_UndeclaredNotification_IsRejected(string text, string? id, string? name) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        long messageId = await fixture.DeliverAsync(fixture.Message());
        Dictionary<string, object> payload = Payload(text);
        if (id != null)
            payload["mentions"] = Mentions((id, name!));

        HttpResponseMessage response = await Send(fixture, messageId, await Key(fixture), payload);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), await response.Content.ReadAsStringAsync());
        Assert.That((await Read(response))["code"], Is.EqualTo("mention-mismatch"));
        Assert.That(fixture.Slack.Posts, Is.Empty);
        Assert.That(await fixture.DeliveriesAsync(), Is.Empty);
    }

    [Test, Parallelizable]
    [Description("Text which is neither a mention tag nor Slack notation is posted as written.")]
    [TestCase("<attribute name=\"a\"/>")]
    [TestCase("an <attachment> and </attachment>")]
    [TestCase("<atom:link/>")]
    [TestCase("set @channel_layer and snake_@here")]
    public async Task PostReply_OrdinaryText_IsPostedUnchanged(string text) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        long messageId = await fixture.DeliverAsync(fixture.Message());

        HttpResponseMessage response = await Send(fixture, messageId, await Key(fixture), Payload(text));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
        Assert.That(Posted(fixture)["text"], Is.EqualTo(text));
    }

    [Test, Parallelizable]
    [Description("A refusal names the part of the text to rewrite to the caller and not to the log.")]
    [TestCase("see <!DOCTYPE html>", "<!DOCTYPE")]
    [TestCase("List<@NonNull String>", "<@NonNull")]
    [TestCase("<!-- note -->", "<!--")]
    [TestCase("hi <!subteam^S0GROUP> there", "<!subteam^S0GROUP>")]
    [TestCase("ping @Here now", "@Here")]
    public async Task PostReply_RefusedText_NamesThePartToRewrite(string text, string refused) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        long messageId = await fixture.DeliverAsync(fixture.Message());
        string key = await Key(fixture);

        HttpResponseMessage response = await Send(fixture, messageId, key, Payload(text));
        Dictionary<string, object> error = await Read(response);
        HttpResponseMessage rewritten = await Send(fixture, messageId, key, Payload("rewritten"));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(error["refusedText"], Is.EqualTo(refused));
        Assert.That((string)error["text"], Does.Contain("Rewrite").And.EndsWith("Refused: " + refused));
        Assert.That(fixture.Logs.Messages.Where(line => line.Contains(refused)), Is.Empty);
        Assert.That(rewritten.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    [Test, Parallelizable]
    [Description("A text far too long to be sent is refused quickly, whatever it consists of.")]
    [TestCase("<at>")]
    [TestCase("<@")]
    [TestCase("_@here")]
    public async Task PostReply_OverlongText_IsRefusedQuickly(string repeated) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        long messageId = await fixture.DeliverAsync(fixture.Message());
        string key = await Key(fixture);
        Dictionary<string, object> payload = Payload(string.Concat(Enumerable.Repeat(repeated, 160000 / repeated.Length)));
        Stopwatch elapsed = Stopwatch.StartNew();

        HttpResponseMessage response = await Send(fixture, messageId, key, payload);

        Assert.That(elapsed.Elapsed, Is.LessThan(TimeSpan.FromSeconds(10)));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(fixture.Slack.Posts, Is.Empty);
    }

    [Test, Parallelizable]
    [Description("One label cannot stand for two users.")]
    public async Task PostReply_OneNameForTwoUsers_IsRejected() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        long messageId = await fixture.DeliverAsync(fixture.Message());
        Dictionary<string, object> payload = Payload("<at>Ada</at>");
        payload["mentions"] = Mentions((SlackFixture.Member, "Ada"), (SlackFixture.Partner, "Ada"));

        HttpResponseMessage response = await Send(fixture, messageId, await Key(fixture), payload);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(fixture.Slack.Posts, Is.Empty);
    }

    [Test, Parallelizable]
    [Description("Only nonblank markdown of at most 12000 characters is taken.")]
    [TestCase("format", "blockKit")]
    [TestCase("format", "adaptiveCard")]
    [TestCase("format", "file")]
    [TestCase("card", null)]
    [TestCase("file", null)]
    [TestCase("body", "  ")]
    [TestCase("length", null)]
    public async Task PostReply_UnsupportedPayload_IsRejected(string field, string? value) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        long messageId = await fixture.DeliverAsync(fixture.Message());
        Dictionary<string, object> payload = Payload();
        switch (field) {
            case "length":
                payload["body"] = new string('x', 12001);
                break;
            case "card" or "file":
                payload[field] = new Dictionary<string, object>();
                break;
            default:
                payload[field] = value!;
                break;
        }

        HttpResponseMessage response = await Send(fixture, messageId, await Key(fixture), payload);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), await response.Content.ReadAsStringAsync());
        Assert.That((await Read(response))["code"], Is.EqualTo("invalid-body"));
        Assert.That(fixture.Slack.Posts, Is.Empty);
    }

    [Test, Parallelizable]
    [Description("A markdown text of exactly 12000 characters is posted.")]
    public async Task PostReply_LongestText_IsPosted() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        long messageId = await fixture.DeliverAsync(fixture.Message());
        Dictionary<string, object> payload = Payload(new string('x', 12000));
        payload["format"] = "markdown";

        HttpResponseMessage response = await Send(fixture, messageId, await Key(fixture), payload);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(fixture.Slack.Posts, Has.Length.EqualTo(1));
    }

    [Test, Parallelizable]
    [Description("Another user, an administrator included, and an expired message get the same answer as an unknown one.")]
    public async Task PostReply_NotTheRecipientOrExpired_Returns404() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        long messageId = await fixture.DeliverAsync(fixture.Message());
        string recipient = await Key(fixture);
        string administrator = await fixture.Database.AddApiKeyAsync(fixture.ListOwnerId, SlackFixture.Pepper, "admin", "read", "write");

        HttpResponseMessage[] foreign = [
            await Send(fixture, messageId, administrator),
            await fixture.GetAsync(ReplyOf(messageId), administrator),
            await fixture.SendAsync(HttpMethod.Put, Rest.Path(TestSetup.BaseUrl, "api/messages", messageId, "replies", Reply, "file"), administrator, Form()),
            await Send(fixture, messageId + 1, recipient)
        ];
        await fixture.Database.Entities.Update<SlackInbound>().Set(row => row.ExpiresAt == 1L).Where(row => row.MessageId == messageId).ExecuteAsync();
        HttpResponseMessage expired = await Send(fixture, messageId, recipient);

        Assert.That(foreign.Append(expired).Select(response => response.StatusCode), Is.All.EqualTo(HttpStatusCode.NotFound));
        Assert.That(fixture.Slack.Posts, Is.Empty);
    }

    [Test, Parallelizable]
    [Description("A file for a Slack message is refused and nothing is sent.")]
    public async Task PutFile_SlackMessage_Returns400() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        long messageId = await fixture.DeliverAsync(fixture.Message());

        HttpResponseMessage response = await fixture.SendAsync(HttpMethod.Put,
            Rest.Path(TestSetup.BaseUrl, "api/messages", messageId, "replies", Reply, "file"), await Key(fixture), Form());

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), await response.Content.ReadAsStringAsync());
        Assert.That((await Read(response))["code"], Is.EqualTo("invalid-file"));
    }

    [Test, Parallelizable]
    [Description("The right to answer which is lost while the conversation is looked up ends the reply before its claim.")]
    [TestCase("disabled")]
    [TestCase("expired")]
    [TestCase("recipient")]
    [TestCase("deleted")]
    public async Task PostReply_RightLostBeforeTheClaim_SendsNothing(string loss) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        long messageId = await fixture.DeliverAsync(fixture.Message(type: "app_mention"));
        string key = await Key(fixture);
        fixture.Slack.Overrides["conversations.info"] = async _ => {
            await Lose(fixture, messageId, loss);
            return SlackApiHandler.Answer(new Dictionary<string, object> { ["ok"] = true, ["channel"] = new Dictionary<string, object>() });
        };

        HttpResponseMessage response = await Send(fixture, messageId, key);

        Assert.That(fixture.Slack.Calls.Count(call => call.Method == "conversations.info"), Is.EqualTo(1));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), await response.Content.ReadAsStringAsync());
        Assert.That(fixture.Slack.Posts, Is.Empty);
        Assert.That(await fixture.DeliveriesAsync(), Is.Empty);
    }

    [Test, Parallelizable]
    [Description("No operation of the channel relies on the claim the core asked for earlier.")]
    [TestCase("disabled")]
    [TestCase("expired")]
    [TestCase("recipient")]
    [TestCase("deleted")]
    public async Task ClaimsAsync_RightLostAfterwards_RefusesEveryOperation(string loss) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        long messageId = await fixture.DeliverAsync(fixture.Message());
        Assert.That((await Send(fixture, messageId, await Key(fixture))).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        using IServiceScope scope = fixture.Services.CreateScope();
        Backend.Services.ReplyChannels.IMessageReplyChannel channel = scope.ServiceProvider
            .GetServices<Backend.Services.ReplyChannels.IMessageReplyChannel>()
            .Single(candidate => candidate.GetType().Name == "SlackReplyChannel");
        Assert.That(await channel.ClaimsAsync(fixture.RecipientId, messageId), Is.True);

        await Lose(fixture, messageId, loss);

        Guid replyId = Guid.Parse(Reply);
        Assert.That(async () => await channel.GetReplyAsync(fixture.RecipientId, messageId, replyId), Throws.InstanceOf(typeof(Pooshit.AspNetCore.Services.Errors.Exceptions.NotFoundException<Message>)));
        Assert.That(async () => await channel.SendReplyAsync(fixture.RecipientId, messageId, Guid.NewGuid(), new MessageReplyBody { Body = "late" }, CancellationToken.None),
            Throws.InstanceOf(typeof(Pooshit.AspNetCore.Services.Errors.Exceptions.NotFoundException<Message>)));
        Assert.That(async () => await channel.StageFileAsync(fixture.RecipientId, messageId, replyId, new MessageFileDescriptor(), Stream.Null, CancellationToken.None),
            Throws.InstanceOf(typeof(Pooshit.AspNetCore.Services.Errors.Exceptions.NotFoundException<Message>)));
        Assert.That(await channel.ClaimsAsync(fixture.RecipientId, messageId), Is.False);
        Assert.That(fixture.Slack.Posts, Has.Length.EqualTo(1));
    }

    static async Task Lose(SlackFixture fixture, long messageId, string loss) {
        switch (loss) {
            case "disabled":
                await fixture.Database.Entities.Update<Backend.Models.Users.User>().Set(user => user.Enabled == false)
                    .Where(user => user.Id == fixture.RecipientId).ExecuteAsync();
                break;
            case "expired":
                await fixture.Database.Entities.Update<SlackInbound>().Set(row => row.ExpiresAt == 1L)
                    .Where(row => row.MessageId == messageId).ExecuteAsync();
                break;
            case "recipient":
                long other = fixture.ListOwnerId;
                await fixture.Database.Entities.Update<SlackInbound>().Set(row => row.RecipientId == other)
                    .Where(row => row.MessageId == messageId).ExecuteAsync();
                break;
            default:
                await fixture.Database.Entities.Delete<SlackInbound>().Where(row => row.MessageId == messageId).ExecuteAsync();
                break;
        }
    }
}
