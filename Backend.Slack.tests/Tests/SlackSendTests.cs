using System.Net;
using System.Text;
using Backend.Models.Nodes;
using Backend.Models.Slack;
using Backend.Models.Users;
using Backend.tests.Fixtures;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Pooshit.AspNetCore.Services.Errors;
using Pooshit.Http.Paths;
using Pooshit.Json;

namespace Backend.tests.Tests;

/// <summary>Messages to Slack which answer nothing.</summary>
[TestFixture, Parallelizable]
public sealed class SlackSendTests {
    const string SendId = "7c1a9e02-3b4d-4f6a-8e21-5d90ab4c7e13";

    static async Task<string> Key(SlackFixture fixture) =>
        await fixture.Database.AddApiKeyAsync(fixture.RecipientId, SlackFixture.Pepper, "read", "write");

    static string Sends() => Rest.Path(TestSetup.BaseUrl, "api/slack/messages");

    static string SendOf(string sendId = SendId) => Rest.Path(TestSetup.BaseUrl, "api/slack/messages", sendId);

    static Dictionary<string, object> ToChannel(string conversationId = SlackFixture.Channel) => new() { ["conversationId"] = conversationId };

    static Dictionary<string, object> ToPerson(string userId = SlackFixture.Member) => new() { ["userId"] = userId };

    static Dictionary<string, object> Payload(Dictionary<string, object>? target = null, string text = "news", string sendId = SendId) =>
        new() { ["sendId"] = sendId, ["target"] = target ?? ToChannel(), ["body"] = text };

    static object[] Mentions(string id) => [new Dictionary<string, object> { ["id"] = id, ["name"] = "Ada" }];

    static Task<HttpResponseMessage> Send(SlackFixture fixture, string key, Dictionary<string, object>? payload = null) =>
        fixture.SendAsync(HttpMethod.Post, Sends(), key,
            new StringContent(Json.WriteString(payload ?? Payload()), Encoding.UTF8, "application/json"));

    static async Task<Dictionary<string, object>> Read(HttpResponseMessage response) =>
        Json.Read<Dictionary<string, object>>(await response.Content.ReadAsStringAsync());

    static Dictionary<string, object> Posted(SlackFixture fixture) => Json.Read<Dictionary<string, object>>(fixture.Slack.Posts.Single());

    static async Task<HttpResponseMessage[]> EveryRoute(SlackFixture fixture, string key) => [
        await Send(fixture, key),
        await Send(fixture, key, Payload(ToPerson(), sendId: "0f5b8a14-9a57-4a43-b0a3-27d1f0c6b9e2")),
        await fixture.GetAsync(SendOf(), key),
        await fixture.GetAsync(Rest.Path(TestSetup.BaseUrl, "api/slack/targets"), key),
        await fixture.GetAsync(Rest.Path(TestSetup.BaseUrl, "api/slack/people"), key)
    ];

    static void Lists(SlackFixture fixture) {
        foreach ((string method, string field) in new[] { ("users.conversations", "channels"), ("users.list", "members") })
            fixture.Slack.Overrides[method] = _ => Task.FromResult(SlackApiHandler.Answer(new Dictionary<string, object> {
                ["ok"] = true, [field] = Array.Empty<object>()
            }));
    }

    static Task<SlackFixture> WithClock(SlackDeadlineClock clock) => SlackFixture.CreateAsync(configureServices: services => {
        services.RemoveAll<TimeProvider>();
        services.AddSingleton<TimeProvider>(clock);
    });

    [Test, Parallelizable]
    [Description("A failure of the database behind a module route answers without statement or database message.")]
    public async Task GetMessage_UnexpectedFailure_AnswersNeutralText() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        string key = await Key(fixture);
        fixture.Database.Entities.DBClient.NonQuery("DROP TABLE slackdelivery");

        using HttpResponseMessage response = await fixture.GetAsync(SendOf(), key);

        string wire = await response.Content.ReadAsStringAsync();
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.InternalServerError), wire);
        Assert.That(wire, Does.Not.Contain("slackdelivery").IgnoreCase);
        ErrorResponse error = Json.Read<ErrorResponse>(wire);
        Assert.That(error.Code, Is.EqualTo("unhandled"));
        Assert.That(error.Text, Does.StartWith("An unexpected error occurred. Error id: "));
    }

    [Test, Parallelizable]
    [Description("A free send is stored with the digest of its payload without the absent user id.")]
    public async Task Fingerprint_FreeSendToConversation_OmitsTheAbsentUser() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        string key = await Key(fixture);

        using HttpResponseMessage response = await Send(fixture, key);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
        Assert.That((await fixture.DeliveriesAsync()).Single().BodyHash, Is.EqualTo("2B35A1A19FEE52BE855C3715FA8EABA0B46779DD615E186B5D04220DE9342AE6"));
    }

    [Test, Parallelizable]
    [Description("A send body which is missing or cannot be read is refused before anything reaches Slack.")]
    public async Task PostMessage_UnusableBody_Returns400([Values("", "null", "{", "[]", "\"file\"")] string body) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        string key = await Key(fixture);

        HttpResponseMessage response = await fixture.SendAsync(HttpMethod.Post, Sends(), key,
            new StringContent(body, Encoding.UTF8, "application/json"));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), await response.Content.ReadAsStringAsync());
        Assert.That((await Read(response))["code"], Is.EqualTo("badparameter"));
        Assert.That(fixture.Slack.Posts, Is.Empty);
    }

    [Test, Parallelizable]
    [Description("A message to a conversation is posted there outside any thread and its receipt names it.")]
    [TestCase("C0OPEN")]
    [TestCase("G0PRIVATE")]
    [TestCase("D0DIRECT")]
    public async Task PostMessage_ToConversation_PostsOutsideThreads(string conversationId) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        string key = await Key(fixture);

        HttpResponseMessage response = await Send(fixture, key, Payload(ToChannel(conversationId)));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
        Dictionary<string, object> receipt = await Read(response);
        Assert.That(new[] { receipt["sendId"], receipt["transport"], receipt["state"], receipt["conversationId"], receipt["outboundActivityId"] },
            Is.EqualTo(new object[] { SendId, "slack", "sent", conversationId, SlackApiHandler.PostedTs }));
        Dictionary<string, object> posted = Posted(fixture);
        Assert.That(new[] { posted["channel"], posted["text"] }, Is.EqualTo(new object[] { conversationId, "news" }));
        Assert.That(posted.ContainsKey("thread_ts"), Is.False);
        Assert.That(fixture.Slack.Openings, Is.Empty);
        Assert.That(fixture.Slack.Calls.Single().Authorization, Is.EqualTo("Bearer " + SlackFixture.BotToken));
    }

    [Test, Parallelizable]
    [Description("A message to a person opens the direct conversation with exactly that person and is posted there.")]
    [TestCase(SlackFixture.Member)]
    [TestCase("W0GRID")]
    public async Task PostMessage_ToPerson_PostsIntoTheOpenedConversation(string userId) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        Dictionary<string, object> payload = Payload(ToPerson(userId), "<at>Ada</at> news");
        payload["mentions"] = Mentions(SlackFixture.Member);

        HttpResponseMessage response = await Send(fixture, await Key(fixture), payload);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
        Assert.That(Json.Read<Dictionary<string, object>>(fixture.Slack.Openings.Single())["users"], Is.EqualTo(userId));
        Assert.That(new[] { Posted(fixture)["channel"], Posted(fixture)["text"] },
            Is.EqualTo(new object[] { "D" + userId, "<@U0MEMBER> news" }));
        Assert.That((await Read(response))["conversationId"], Is.EqualTo("D" + userId));
    }

    [Test, Parallelizable]
    [Description("Only a user the sender setting names sends or reads a receipt or a list, and Slack is not asked.")]
    [TestCase("not-set")]
    [TestCase("empty")]
    [TestCase("other-user")]
    public async Task PostMessage_CallerNotAllowed_Returns403(string state) {
        using SlackFixture fixture = await SlackFixture.CreateAsync(allowSender: false);
        string key = await Key(fixture);
        if (state == "empty")
            await fixture.SetSendersAsync();
        if (state == "other-user")
            await fixture.SetSendersAsync(999999);

        HttpResponseMessage[] responses = await EveryRoute(fixture, key);

        Assert.That(responses.Select(response => response.StatusCode), Is.All.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(fixture.Slack.Calls, Is.Empty);
        Assert.That(await fixture.DeliveriesAsync(), Is.Empty);
    }

    [Test, Parallelizable]
    [Description("A list node of the former kind allows nobody while the setting is not set.")]
    public async Task PostMessage_FormerSenderNodeOnly_Returns403() {
        using SlackFixture fixture = await SlackFixture.CreateAsync(allowSender: false);
        string key = await Key(fixture);
        await fixture.Database.AddNodeAsync("slack-allowed-senders", "senders", fixture.AdministratorId, NodeAccess.Read,
            fixture.RecipientId.ToString());

        HttpResponseMessage response = await Send(fixture, key);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), await response.Content.ReadAsStringAsync());
        Assert.That(fixture.Slack.Calls, Is.Empty);
    }

    [Test, Parallelizable]
    [Description("A sender setting stored over the settings endpoint decides, and deleting it closes sending.")]
    public async Task PostMessage_SendersSetOverTheEndpoint_AllowsOnlyWhileSet() {
        using SlackFixture fixture = await SlackFixture.CreateAsync(allowSender: false);
        string key = await Key(fixture);
        string administrator = await fixture.Database.AddApiKeyAsync(fixture.AdministratorId, SlackFixture.Pepper, "admin", "read", "write");
        string address = Rest.Path(TestSetup.BaseUrl, "api/settings", SlackFixture.SenderSetting);

        HttpResponseMessage set = await fixture.SendAsync(HttpMethod.Put, address, administrator,
            new StringContent("{\"value\":[" + fixture.RecipientId + "]}", Encoding.UTF8, "application/json"));
        HttpResponseMessage allowed = await Send(fixture, key);
        HttpResponseMessage removed = await fixture.SendAsync(HttpMethod.Delete, address, administrator);
        HttpResponseMessage refused = await Send(fixture, key, Payload(sendId: Guid.NewGuid().ToString("D")));

        Assert.That(new[] { set.StatusCode, allowed.StatusCode, removed.StatusCode }, Is.All.EqualTo(HttpStatusCode.OK));
        Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
    }

    [Test, Parallelizable]
    [Description("A stored sender value which can not be read is an error and sends nothing.")]
    public async Task PostMessage_StoredSendersUnreadable_Returns500() {
        using SlackFixture fixture = await SlackFixture.CreateAsync(allowSender: false);
        string key = await Key(fixture);
        await fixture.Database.SetSettingAsync(SlackFixture.SenderSetting, "garbage");

        HttpResponseMessage response = await Send(fixture, key);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.InternalServerError));
        Assert.That(fixture.Slack.Calls, Is.Empty);
    }

    [Test, Parallelizable]
    [Description("A user added to or removed from the sender setting counts from the next request on.")]
    public async Task PostMessage_SendersChanged_TakesEffectWithoutRestart([Values(false, true)] bool postgres) {
        using SlackFixture fixture = await SlackFixture.CreateAsync(postgres, allowSender: false);
        string key = await Key(fixture);
        await fixture.SetSendersAsync(999999);
        HttpResponseMessage[] before = await EveryRoute(fixture, key);
        Lists(fixture);

        await fixture.SetSendersAsync(999999, fixture.RecipientId);
        HttpResponseMessage[] added = await EveryRoute(fixture, key);
        await fixture.SetSendersAsync(999999);
        HttpResponseMessage[] deleted = await EveryRoute(fixture, key);

        Assert.That(before.Select(response => response.StatusCode), Is.All.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(added.Select(response => response.StatusCode), Is.All.EqualTo(HttpStatusCode.OK));
        Assert.That(deleted.Select(response => response.StatusCode), Is.All.EqualTo(HttpStatusCode.Forbidden));
    }

    [Test, Parallelizable]
    [Description("The right to send which is lost while the conversation is opened ends the send before its claim.")]
    public async Task PostMessage_RightLostBeforeTheClaim_SendsNothing([Values("disabled", "sender-removed")] string lost,
        [Values(false, true)] bool postgres) {
        using SlackFixture fixture = await SlackFixture.CreateAsync(postgres, allowSender: false);
        string key = await Key(fixture);
        await fixture.SetSendersAsync(fixture.RecipientId);
        fixture.Slack.Overrides["conversations.open"] = async _ => {
            if (lost == "disabled")
                await fixture.Database.Entities.Update<User>().Set(user => user.Enabled == false)
                    .Where(user => user.Id == fixture.RecipientId).ExecuteAsync();
            else
                await fixture.SetSendersAsync();
            return SlackApiHandler.Answer(new Dictionary<string, object> {
                ["ok"] = true, ["channel"] = new Dictionary<string, object> { ["id"] = "D0PERSON" }
            });
        };

        HttpResponseMessage response = await Send(fixture, key, Payload(ToPerson()));

        Assert.That(fixture.Slack.Openings, Has.Length.EqualTo(1));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), await response.Content.ReadAsStringAsync());
        Assert.That(fixture.Slack.Posts, Is.Empty);
        Assert.That(await fixture.DeliveriesAsync(), Is.Empty);
    }

    [Test, Parallelizable]
    [Description("Sending needs the write permission, reading a receipt or a list the read permission, and each a credential.")]
    public async Task PostMessage_KeyWithoutPermission_IsRefused() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        string writer = await Key(fixture);
        string reader = await fixture.Database.AddApiKeyAsync(fixture.RecipientId, SlackFixture.Pepper, "read");
        string empty = await fixture.Database.AddApiKeyAsync(fixture.RecipientId, SlackFixture.Pepper);
        Assert.That((await Send(fixture, writer)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        string[] reads = [SendOf(), Rest.Path(TestSetup.BaseUrl, "api/slack/targets"), Rest.Path(TestSetup.BaseUrl, "api/slack/people")];

        HttpResponseMessage readOnlySend = await Send(fixture, reader, Payload(sendId: Guid.NewGuid().ToString("D")));
        List<HttpStatusCode> readOnly = new(), without = new(), anonymous = new();
        foreach (string address in reads) {
            readOnly.Add((await fixture.GetAsync(address, reader)).StatusCode);
            without.Add((await fixture.GetAsync(address, empty)).StatusCode);
            anonymous.Add((await fixture.GetAsync(address)).StatusCode);
        }

        Assert.That(readOnlySend.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(readOnly, Is.All.EqualTo(HttpStatusCode.OK));
        Assert.That(without, Is.All.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(anonymous, Is.All.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(fixture.Slack.Posts, Has.Length.EqualTo(1));
    }

    [Test, Parallelizable]
    [Description("When the conversation with a person is not opened nothing is sent or recorded and the UUID stays usable.")]
    [TestCase(200, """{"ok":false,"error":"user_not_found"}""", "user_not_found")]
    [TestCase(200, """{"ok":true}""", null)]
    [TestCase(200, """{"ok":true,"channel":{}}""", null)]
    [TestCase(200, "not json", null)]
    [TestCase(500, """{"ok":true,"channel":{"id":"D0NOT"}}""", null)]
    [TestCase(0, "", null)]
    public async Task PostMessage_OpeningConversationFails_LeavesSendIdUsable(int status, string answer, string? code) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        string key = await Key(fixture);
        fixture.Slack.Overrides["conversations.open"] = _ => status == 0
            ? throw new HttpRequestException("connection lost")
            : Task.FromResult(new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(answer, Encoding.UTF8, "application/json") });

        HttpResponseMessage refused = await Send(fixture, key, Payload(ToPerson()));

        Assert.That(fixture.Slack.Openings, Has.Length.EqualTo(1));
        Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.BadGateway), await refused.Content.ReadAsStringAsync());
        Dictionary<string, object> error = await Read(refused);
        Assert.That(error["code"], Is.EqualTo("send_unavailable"));
        Assert.That(error.GetValueOrDefault("slackCode"), Is.EqualTo(code));
        Assert.That(await fixture.DeliveriesAsync(), Is.Empty);
        Assert.That(fixture.Slack.Posts, Is.Empty);
        Assert.That(fixture.Logs.Messages, Does.Contain($"event=slack.open.refused status={(status == 0 ? "(null)" : status)} error={code ?? "(null)"}"));
        fixture.Slack.Overrides.Clear();
        Assert.That((await Send(fixture, key, Payload(ToPerson()))).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(fixture.Slack.Posts, Has.Length.EqualTo(1));
    }

    [Test, Parallelizable]
    [Description("A rate limit while opening sends nothing and hands Slack's waiting time to the caller.")]
    public async Task PostMessage_OpeningConversationRateLimited_Returns429WithRetryAfter() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        string key = await Key(fixture);
        fixture.Slack.Overrides["conversations.open"] = _ => {
            HttpResponseMessage limited = new(HttpStatusCode.TooManyRequests);
            limited.Headers.Add("Retry-After", "30");
            return Task.FromResult(limited);
        };

        HttpResponseMessage response = await Send(fixture, key, Payload(ToPerson()));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.TooManyRequests), await response.Content.ReadAsStringAsync());
        Dictionary<string, object> error = await Read(response);
        Assert.That(new[] { error["code"], error.GetValueOrDefault("slackCode"), error.GetValueOrDefault("retryAfter") },
            Is.EqualTo(new object[] { "send_rate_limited", "ratelimited", 30L }));
        Assert.That(fixture.Logs.Messages, Does.Contain("event=slack.open.refused status=429 error=(null)"));
        Assert.That(await fixture.DeliveriesAsync(), Is.Empty);
        fixture.Slack.Overrides.Clear();
        Assert.That((await Send(fixture, key, Payload(ToPerson()))).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(fixture.Slack.Posts, Has.Length.EqualTo(1));
    }

    [Test, Parallelizable]
    [Description("A failed opening does not deny what another request has meanwhile recorded under the same UUID.")]
    [TestCase(200, HttpStatusCode.OK, "sent")]
    [TestCase(500, HttpStatusCode.Conflict, "send_outcome_unknown")]
    public async Task PostMessage_OpeningFailsAfterAnotherRequestSent_AnswersFromTheRecord(int posted, HttpStatusCode expected, string outcome) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        string key = await Key(fixture);
        TaskCompletionSource arrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<HttpResponseMessage> slow = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int openings = 0;
        fixture.Slack.Overrides["conversations.open"] = _ => {
            if (Interlocked.Increment(ref openings) > 1)
                return Task.FromResult(SlackApiHandler.Answer(new Dictionary<string, object> {
                    ["ok"] = true, ["channel"] = new Dictionary<string, object> { ["id"] = "D0PERSON" }
                }));
            arrived.TrySetResult();
            return slow.Task;
        };
        if (posted != 200)
            fixture.Slack.Overrides["chat.postMessage"] = _ => Task.FromResult(new HttpResponseMessage((HttpStatusCode)posted));

        Task<HttpResponseMessage> overtaken = Send(fixture, key, Payload(ToPerson()));
        await arrived.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Send(fixture, key, Payload(ToPerson()));
        Assert.That(await fixture.DeliveriesAsync(), Has.Count.EqualTo(1));
        slow.SetResult(SlackApiHandler.Answer(new Dictionary<string, object> { ["ok"] = false, ["error"] = "internal_error" }));
        HttpResponseMessage response = await overtaken.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.That(response.StatusCode, Is.EqualTo(expected), await response.Content.ReadAsStringAsync());
        Dictionary<string, object> answer = await Read(response);
        Assert.That(answer[expected == HttpStatusCode.OK ? "state" : "code"], Is.EqualTo(outcome));
        Assert.That(fixture.Slack.Posts, Has.Length.EqualTo(1));
    }

    [Test, Parallelizable]
    [Description("An opening which outlives its time limit sends and records nothing.")]
    public async Task PostMessage_OpeningConversationTimesOut_LeavesSendIdUsable() {
        SlackDeadlineClock clock = new();
        using SlackFixture fixture = await WithClock(clock);
        string key = await Key(fixture);
        TaskCompletionSource arrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<HttpResponseMessage> silence = new();
        fixture.Slack.Overrides["conversations.open"] = _ => {
            arrived.TrySetResult();
            return silence.Task;
        };

        Task<HttpResponseMessage> pending = Send(fixture, key, Payload(ToPerson()));
        await arrived.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.That(clock.Fire(TimeSpan.FromSeconds(5)), Is.EqualTo(1));
        HttpResponseMessage refused = await pending.WaitAsync(TimeSpan.FromSeconds(10));
        silence.TrySetCanceled();

        Assert.That((await Read(refused))["code"], Is.EqualTo("send_unavailable"));
        Assert.That(fixture.Slack.Posts, Is.Empty);
        Assert.That(await fixture.DeliveriesAsync(), Is.Empty);
    }

    [Test, Parallelizable]
    [Description("A channel the bot no longer belongs to fails the send with Slack's code, and an explicit retry is permitted.")]
    [TestCase("not_in_channel")]
    [TestCase("channel_not_found")]
    public async Task PostMessage_BotRemovedFromChannel_ReportsFailed(string code) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        string key = await Key(fixture);
        fixture.Slack.Fail("chat.postMessage", code);

        HttpResponseMessage response = await Send(fixture, key);
        Dictionary<string, object> receipt = await Read(await fixture.GetAsync(SendOf(), key));
        fixture.Slack.Overrides.Clear();
        Dictionary<string, object> retried = await Read(await Send(fixture, key));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadGateway));
        Dictionary<string, object> error = await Read(response);
        Assert.That(new[] { error["code"], error["slackCode"] }, Is.EqualTo(new object[] { "send_failed", code }));
        Assert.That(new[] { receipt["state"], receipt["slackCode"] }, Is.EqualTo(new object[] { "failed", code }));
        Assert.That(retried["state"], Is.EqualTo("sent"));
        Assert.That(fixture.Slack.Posts, Has.Length.EqualTo(2));
    }

    [Test, Parallelizable]
    [Description("A retry of a failed send to a person goes into the conversation of the first attempt without opening it again.")]
    public async Task PostMessage_RetryOfFailedSendToPerson_KeepsTheConversation() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        string key = await Key(fixture);
        fixture.Slack.Fail("chat.postMessage", "is_archived");
        await Send(fixture, key, Payload(ToPerson()));
        fixture.Slack.Overrides.Clear();
        fixture.Slack.Fail("conversations.open", "missing_scope");

        HttpResponseMessage retried = await Send(fixture, key, Payload(ToPerson()));

        Assert.That(retried.StatusCode, Is.EqualTo(HttpStatusCode.OK), await retried.Content.ReadAsStringAsync());
        Assert.That(fixture.Slack.Openings, Has.Length.EqualTo(1));
        Assert.That(fixture.Slack.Posts.Select(post => Json.Read<Dictionary<string, object>>(post)["channel"]),
            Is.EqualTo(new[] { "D" + SlackFixture.Member, "D" + SlackFixture.Member }));
    }

    [Test, Parallelizable]
    [Description("A repeated UUID returns the stored receipt without asking Slack anything.")]
    public async Task PostMessage_RepeatedId_ReturnsStoredReceiptWithoutSending([Values(false, true)] bool person,
        [Values(false, true)] bool postgres) {
        using SlackFixture fixture = await SlackFixture.CreateAsync(postgres);
        string key = await Key(fixture);
        Dictionary<string, object> payload = Payload(person ? ToPerson() : ToChannel());

        Dictionary<string, object> first = await Read(await Send(fixture, key, payload));
        int calls = fixture.Slack.Calls.Length;
        Dictionary<string, object> repeated = await Read(await Send(fixture, key, payload));
        Dictionary<string, object> read = await Read(await fixture.GetAsync(SendOf(), key));

        Assert.That(first["state"], Is.EqualTo("sent"));
        Assert.That(repeated, Is.EqualTo(first));
        Assert.That(read, Is.EqualTo(first));
        Assert.That(fixture.Slack.Calls.Length, Is.EqualTo(calls));
    }

    [Test, Parallelizable]
    [Description("Another text, mention or destination under a used UUID is refused without asking Slack anything.")]
    [TestCase("text", false)]
    [TestCase("text", true)]
    [TestCase("mention", false)]
    [TestCase("conversation", false)]
    [TestCase("person", true)]
    [TestCase("conversation-to-person", false)]
    [TestCase("person-to-conversation", true)]
    public async Task PostMessage_ChangedRequestUnderUsedId_IsRefused(string changed, bool person) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        string key = await Key(fixture);
        Dictionary<string, object> payload = Payload(person ? ToPerson() : ToChannel(), "<at>Ada</at>");
        payload["mentions"] = Mentions(SlackFixture.Member);
        Assert.That((await Send(fixture, key, payload)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        int calls = fixture.Slack.Calls.Length;

        switch (changed) {
            case "text":
                payload["body"] = "<at>Ada</at>!";
                break;
            case "mention":
                payload["mentions"] = Mentions(SlackFixture.Partner);
                break;
            case "conversation":
                payload["target"] = ToChannel("C0OTHER");
                break;
            case "person":
                payload["target"] = ToPerson(SlackFixture.Partner);
                break;
            case "conversation-to-person":
                payload["target"] = ToPerson();
                break;
            default:
                payload["target"] = ToChannel("D" + SlackFixture.Member);
                break;
        }
        HttpResponseMessage response = await Send(fixture, key, payload);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), await response.Content.ReadAsStringAsync());
        Assert.That((await Read(response))["code"], Is.EqualTo("send_conflict"));
        Assert.That(fixture.Slack.Calls.Length, Is.EqualTo(calls));
    }

    [Test, Parallelizable]
    [Description("Two requests with one UUID at once post one message.")]
    public async Task PostMessage_SameIdAtOnce_PostsOnce([Values(false, true)] bool person, [Values(false, true)] bool postgres) {
        using SlackFixture fixture = await SlackFixture.CreateAsync(postgres);
        string key = await Key(fixture);
        Dictionary<string, object> payload = Payload(person ? ToPerson() : ToChannel());

        HttpResponseMessage[] responses = await Task.WhenAll(Send(fixture, key, payload), Send(fixture, key, payload));

        Assert.That(fixture.Slack.Posts, Has.Length.EqualTo(1));
        HttpStatusCode[] statuses = responses.Select(response => response.StatusCode).ToArray();
        Assert.That(statuses, Has.Some.EqualTo(HttpStatusCode.OK));
        Assert.That(statuses, Has.All.EqualTo(HttpStatusCode.OK).Or.EqualTo(HttpStatusCode.Conflict));
    }

    [Test, Parallelizable]
    [Description("A send which outlives its time limit is unknown and is not sent again.")]
    public async Task PostMessage_SlackTimeout_ReportsUnknownAndRefusesResend() {
        SlackDeadlineClock clock = new();
        using SlackFixture fixture = await WithClock(clock);
        string key = await Key(fixture);
        TaskCompletionSource arrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<HttpResponseMessage> silence = new();
        fixture.Slack.Overrides["chat.postMessage"] = _ => {
            arrived.TrySetResult();
            return silence.Task;
        };

        Task<HttpResponseMessage> pending = Send(fixture, key);
        await arrived.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.That(clock.Fire(TimeSpan.FromSeconds(15)), Is.EqualTo(1));
        HttpResponseMessage response = await pending.WaitAsync(TimeSpan.FromSeconds(10));
        fixture.Slack.Overrides.Clear();
        HttpResponseMessage resend = await Send(fixture, key);
        Dictionary<string, object> receipt = await Read(await fixture.GetAsync(SendOf(), key));
        silence.TrySetCanceled();

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadGateway));
        Assert.That((await Read(response))["code"], Is.EqualTo("send_outcome_unknown"));
        Assert.That(receipt["state"], Is.EqualTo("unknown"));
        Assert.That(resend.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        Assert.That((await Read(resend))["code"], Is.EqualTo("send_outcome_unknown"));
        Assert.That(fixture.Slack.Posts, Has.Length.EqualTo(1));
    }

    [Test, Parallelizable]
    [Description("A rate limit posts nothing and hands Slack's waiting time to the caller.")]
    public async Task PostMessage_RateLimited_Returns429WithRetryAfter() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        string key = await Key(fixture);
        fixture.Slack.Overrides["chat.postMessage"] = _ => {
            HttpResponseMessage limited = new(HttpStatusCode.TooManyRequests);
            limited.Headers.Add("Retry-After", "30");
            return Task.FromResult(limited);
        };

        HttpResponseMessage response = await Send(fixture, key);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.TooManyRequests));
        Dictionary<string, object> error = await Read(response);
        Assert.That(new[] { error["code"], error["retryAfter"] }, Is.EqualTo(new object[] { "send_rate_limited", 30L }));
    }

    [Test, Parallelizable]
    [Description("A free send notifies nobody who is not declared and opens no conversation for a refused text.")]
    [TestCase("<!channel>")]
    [TestCase("ping @here")]
    [TestCase("<@U0OTHER>")]
    public async Task PostMessage_UndeclaredNotification_IsRejected(string text) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();

        HttpResponseMessage response = await Send(fixture, await Key(fixture), Payload(ToPerson(), text));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), await response.Content.ReadAsStringAsync());
        Assert.That((await Read(response))["code"], Is.EqualTo("mention-mismatch"));
        Assert.That(fixture.Slack.Calls, Is.Empty);
        Assert.That(await fixture.DeliveriesAsync(), Is.Empty);
    }

    [Test, Parallelizable]
    [Description("A send needs a nonzero UUID, exactly one well-formed Slack id as destination and a markdown payload.")]
    [TestCase("sendId", null)]
    [TestCase("sendId", "once")]
    [TestCase("sendId", "00000000-0000-0000-0000-000000000000")]
    [TestCase("target", null)]
    [TestCase("target", "{}")]
    [TestCase("target", """{"conversationId":"C0OPEN","userId":"U0MEMBER"}""")]
    [TestCase("target", """{"conversationId":"U0MEMBER","userId":"U0PARTNER"}""")]
    [TestCase("target", """{"userId":"U0MEMBER,U0PARTNER"}""")]
    [TestCase("target", """{"userId":"C0OPEN"}""")]
    [TestCase("target", """{"conversationId":"U0MEMBER"}""")]
    [TestCase("target", """{"conversationId":"#general"}""")]
    [TestCase("target", """{"conversationId":""}""")]
    [TestCase("format", "\"blockKit\"")]
    [TestCase("body", "\" \"")]
    public async Task PostMessage_InvalidRequest_Returns400(string field, string? value) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        Dictionary<string, object> payload = Payload();
        if (value == null)
            payload.Remove(field);
        else
            payload[field] = value.StartsWith('{') || value.StartsWith('"') ? Json.Read<object>(value) : value;

        HttpResponseMessage response = await Send(fixture, await Key(fixture), payload);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), await response.Content.ReadAsStringAsync());
        Assert.That((await Read(response))["code"], Is.EqualTo("invalid-body"));
        Assert.That(fixture.Slack.Calls, Is.Empty);
    }

    [Test, Parallelizable]
    [Description("A receipt is read by its sender alone; another allowed sender and the reply routes do not find it.")]
    public async Task GetMessage_AnotherSender_Returns404() {
        using SlackFixture fixture = await SlackFixture.CreateAsync(allowSender: false);
        await fixture.SetSendersAsync(fixture.RecipientId, fixture.AdministratorId);
        string sender = await Key(fixture);
        string other = await fixture.Database.AddApiKeyAsync(fixture.AdministratorId, SlackFixture.Pepper, "admin", "read", "write");
        Assert.That((await Send(fixture, sender)).StatusCode, Is.EqualTo(HttpStatusCode.OK));

        HttpResponseMessage own = await fixture.GetAsync(SendOf(), sender);
        HttpResponseMessage foreign = await fixture.GetAsync(SendOf(), other);
        HttpResponseMessage asReply = await fixture.GetAsync(Rest.Path(TestSetup.BaseUrl, "api/messages", 0L, "replies", SendId), sender);
        HttpResponseMessage unused = await fixture.GetAsync(SendOf(Guid.NewGuid().ToString("D")), sender);

        Assert.That(own.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(new[] { foreign.StatusCode, asReply.StatusCode, unused.StatusCode }, Is.All.EqualTo(HttpStatusCode.NotFound));
        Assert.That((await Read(foreign))["code"], Is.EqualTo("send_not_found"));
    }

    [Test, Parallelizable]
    [Description("The record of a reply is not the receipt of a free send with its UUID, and the UUID is still free to send with.")]
    public async Task GetMessage_UuidOfAReply_Returns404() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        long messageId = await fixture.DeliverAsync(fixture.Message());
        string key = await Key(fixture);
        HttpResponseMessage reply = await fixture.SendAsync(HttpMethod.Post,
            Rest.Path(TestSetup.BaseUrl, "api/messages", messageId, "replies"), key,
            new StringContent(Json.WriteString(new Dictionary<string, object> { ["replyId"] = SendId, ["body"] = "answer" }),
                Encoding.UTF8, "application/json"));
        Assert.That(reply.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        HttpResponseMessage asSend = await fixture.GetAsync(SendOf(), key);
        HttpResponseMessage sent = await Send(fixture, key);

        Assert.That(asSend.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(sent.StatusCode, Is.EqualTo(HttpStatusCode.OK), await sent.Content.ReadAsStringAsync());
        Assert.That(fixture.Slack.Posts, Has.Length.EqualTo(2));
    }
}
