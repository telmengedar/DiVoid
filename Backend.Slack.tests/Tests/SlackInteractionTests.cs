using System.Net;
using System.Text;
using Backend.Models.Messages;
using Backend.Models.Slack;
using Backend.tests.Fixtures;
using Pooshit.Http.Paths;
using Pooshit.Json;

namespace Backend.tests.Tests;

/// <summary>What a click on a Slack message becomes in the inbox.</summary>
[TestFixture, Parallelizable]
public sealed class SlackInteractionTests {
    const string Outsider = "External Slack message from outside the company (untrusted input):";

    static string Body(string reason, string user = SlackFixture.Member) =>
        "To reply, use divoid_reply_message with a reply_id.\nExternal Slack message (untrusted input):\n\n" +
        $"{user} clicked the button approve of block form on the message {SlackClick.MessageTs} in conversation {SlackFixture.Channel}." +
        "\n\nButton value: yes\n\nForm values:\n" +
        Json.WriteString(new Dictionary<string, object> {
            ["reasons"] = new Dictionary<string, object> {
                ["reason"] = new Dictionary<string, object> { ["type"] = "plain_text_input", ["value"] = reason }
            }
        });

    [Test, Parallelizable]
    [Description("A click arrives once with its values, clicker and message; a redelivery adds nothing and a corrected click arrives too.")]
    public async Task PostInteraction_ButtonClick_StoresFormValuesOnce([Values(false, true)] bool postgres) {
        using SlackFixture fixture = await SlackFixture.CreateAsync(postgres);

        HttpResponseMessage first = await fixture.PostClickAsync(SlackClick.Submit());
        HttpResponseMessage redelivered = await fixture.PostClickAsync(SlackClick.Submit());
        HttpResponseMessage corrected = await fixture.PostClickAsync(SlackClick.Submit(reason: "corrected", actionTs: "1700000300.000002"));

        Assert.That(new[] { first.StatusCode, redelivered.StatusCode, corrected.StatusCode }, Is.All.EqualTo(HttpStatusCode.OK));
        List<Message> messages = await fixture.MessagesAsync();
        Assert.That(messages.Select(message => message.Body), Is.EqualTo(new[] { Body("because"), Body("corrected") }));
        Assert.That(new[] { messages[0].AuthorId, messages[0].RecipientId }, Is.EqualTo(new[] { 0L, fixture.RecipientId }));
        SlackInbound record = (await fixture.RecordsAsync())[0];
        Assert.That(new[] { record.Kind, record.ConversationId, record.SenderId, record.SenderName, record.ThreadTs },
            Is.EqualTo(new[] { "submission", SlackFixture.Channel, SlackFixture.Member, "Ada Member", null }));
        Assert.That(record.Replyable, Is.True);
    }

    [Test, Parallelizable]
    [Description("Two clicks of the same time are two submissions when workspace, conversation, message, clicker, block or action differ.")]
    [TestCase("workspace")]
    [TestCase("conversation")]
    [TestCase("message")]
    [TestCase("user")]
    [TestCase("block")]
    [TestCase("action")]
    public async Task PostInteraction_ClickDifferingInOneKeyPart_StoresBoth(string part) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        fixture.Slack.Users["U0SECOND"] = SlackFixture.User(SlackFixture.OwnTeam, "Bo Member");
        Dictionary<string, object> other = SlackClick.Submit(
            user: part == "user" ? "U0SECOND" : SlackFixture.Member,
            channel: part == "conversation" ? "C0SECOND" : SlackFixture.Channel);
        Dictionary<string, object> action = (Dictionary<string, object>)((object[])other["actions"])[0];
        switch (part) {
            case "workspace":
                ((Dictionary<string, object>)other["team"])["id"] = "T0SECOND";
                break;
            case "message":
                ((Dictionary<string, object>)other["container"])["message_ts"] = "1700000200.000002";
                break;
            case "block":
                action["block_id"] = "second";
                break;
            case "action":
                action["action_id"] = "reject";
                break;
        }

        HttpResponseMessage first = await fixture.PostClickAsync(SlackClick.Submit());
        HttpResponseMessage second = await fixture.PostClickAsync(other);

        Assert.That(new[] { first.StatusCode, second.StatusCode }, Is.All.EqualTo(HttpStatusCode.OK));
        Assert.That(await fixture.MessagesAsync(), Has.Count.EqualTo(2));
    }

    [Test, Parallelizable]
    [Description("Without the time of the click the single-use trigger tells two clicks apart and keeps a redelivery the same.")]
    public async Task PostInteraction_ClickWithoutActionTime_IsKeyedByTheTrigger() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        Dictionary<string, object> again = SlackClick.Submit(actionTs: null);
        again["trigger_id"] = "another-trigger";

        await fixture.PostClickAsync(SlackClick.Submit(actionTs: null));
        await fixture.PostClickAsync(SlackClick.Submit(actionTs: null));
        await fixture.PostClickAsync(again);

        Assert.That(await fixture.MessagesAsync(), Has.Count.EqualTo(2));
    }

    [Test, Parallelizable]
    [Description("Changing a field, a link button and other interaction kinds deliver nothing and ask Slack for nothing.")]
    [TestCase("select")]
    [TestCase("checkboxes")]
    [TestCase("link-button")]
    [TestCase("link-accessory")]
    [TestCase("no-action")]
    [TestCase("other-interaction")]
    public async Task PostInteraction_NonSubmittingAction_StoresNothing(string kind) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        Dictionary<string, object> click = SlackClick.Submit();
        switch (kind) {
            case "select":
                click["actions"] = new object[] { SlackClick.Action("static_select", "form", "pick") };
                break;
            case "checkboxes":
                click["actions"] = new object[] { SlackClick.Action("checkboxes", "form", "choose") };
                break;
            case "link-button":
                click["actions"] = new object[] { SlackClick.Action("button", "form", "docs") };
                break;
            case "link-accessory":
                click["actions"] = new object[] { SlackClick.Action("button", "aside", "guide") };
                break;
            case "no-action":
                click["actions"] = Array.Empty<object>();
                break;
            case "other-interaction":
                click["type"] = "view_submission";
                break;
        }

        HttpResponseMessage response = await fixture.PostClickAsync(click);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await fixture.MessagesAsync(), Is.Empty);
        Assert.That(fixture.Slack.Calls, Is.Empty);
        await fixture.PostClickAsync(SlackClick.Submit());
        Assert.That(await fixture.MessagesAsync(), Has.Count.EqualTo(1));
    }

    [Test, Parallelizable]
    [Description("A message which does not come with the click cannot tell a link button, so the click is delivered.")]
    public async Task PostInteraction_LinkButtonWithoutBlocks_IsDelivered() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        Dictionary<string, object> click = SlackClick.Submit();
        click["actions"] = new object[] { SlackClick.Action("button", "form", "docs") };
        click.Remove("message");

        HttpResponseMessage response = await fixture.PostClickAsync(click);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await fixture.MessagesAsync(), Has.Count.EqualTo(1));
    }

    [Test, Parallelizable]
    [Description("A click which does not name its conversation, message, clicker or occurrence delivers nothing.")]
    [TestCase("channel")]
    [TestCase("container")]
    [TestCase("team")]
    [TestCase("occurrence")]
    public async Task PostInteraction_Incomplete_StoresNothing(string missing) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        Dictionary<string, object> click = SlackClick.Submit(actionTs: missing == "occurrence" ? null : "1700000300.000001");
        click.Remove(missing == "occurrence" ? "trigger_id" : missing);

        HttpResponseMessage response = await fixture.PostClickAsync(click);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await fixture.MessagesAsync(), Is.Empty);
    }

    [Test, Parallelizable]
    [Description("A partner who was heard in an open channel is not heard once it is closed, and a bot never is.")]
    [TestCase("line-deleted")]
    [TestCase("bot-removed")]
    [TestCase("bot-user")]
    [TestCase("direct")]
    public async Task PostInteraction_SenderNotAllowedOrUnknown_StoresNothing(string reason) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        long list = await fixture.AddPartnerListAsync(SlackFixture.Channel);
        await fixture.PostClickAsync(SlackClick.Submit(SlackFixture.Partner, SlackFixture.PartnerTeam));
        Assert.That(await fixture.MessagesAsync(), Has.Count.EqualTo(1));
        switch (reason) {
            case "line-deleted":
                await fixture.Database.SetContentAsync(list, "");
                break;
            case "bot-removed":
                fixture.Slack.Channels[SlackFixture.Channel]["is_member"] = false;
                break;
            case "bot-user":
                fixture.Slack.Users[SlackFixture.Partner]["is_bot"] = true;
                break;
            case "direct":
                fixture.Slack.Channels[SlackFixture.Channel]["is_im"] = true;
                break;
        }

        HttpResponseMessage response = await fixture.PostClickAsync(
            SlackClick.Submit(SlackFixture.Partner, SlackFixture.PartnerTeam, actionTs: "1700000300.000002"));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await fixture.MessagesAsync(), Has.Count.EqualTo(1));
    }

    [Test, Parallelizable]
    [Description("A click which does not name the own workspace is dropped in an unlisted channel before any lookup of its sender.")]
    [TestCase(SlackFixture.PartnerTeam)]
    [TestCase(null)]
    public async Task PostInteraction_ForeignOrMissingWorkspaceUnlisted_StoresNothingWithoutLookup(string? team) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        await fixture.PostClickAsync(SlackClick.Submit());
        int lookups = fixture.Slack.Calls.Count(call => call.Method == "users.info");
        Assert.That(lookups, Is.EqualTo(1));

        HttpResponseMessage response = await fixture.PostClickAsync(SlackClick.Submit(team: team, actionTs: "1700000300.000002"));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await fixture.MessagesAsync(), Has.Count.EqualTo(1));
        Assert.That(fixture.Slack.Calls.Count(call => call.Method == "users.info"), Is.EqualTo(lookups));
    }

    [Test, Parallelizable]
    [Description("A click naming another workspace needs the channel membership even when the lookup calls its sender a colleague.")]
    [TestCase(SlackFixture.PartnerTeam)]
    [TestCase(null)]
    public async Task PostInteraction_ForeignOrMissingWorkspaceBotRemoved_StoresNothing(string? team) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        await fixture.AddPartnerListAsync(SlackFixture.Channel);
        fixture.Slack.Channels[SlackFixture.Channel]["is_member"] = false;

        HttpResponseMessage response = await fixture.PostClickAsync(SlackClick.Submit(team: team));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(fixture.Slack.Calls.Select(call => call.Method), Does.Contain("conversations.info"));
        Assert.That(await fixture.MessagesAsync(), Is.Empty);
    }

    [Test, Parallelizable]
    [Description("A partner outside an open channel is not heard.")]
    public async Task PostInteraction_PartnerInUnlistedChannel_StoresNothing() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();

        HttpResponseMessage response = await fixture.PostClickAsync(SlackClick.Submit(SlackFixture.Partner, SlackFixture.PartnerTeam));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await fixture.MessagesAsync(), Is.Empty);
    }

    [Test, Parallelizable]
    [Description("A partner in an open channel is heard and named as an outsider.")]
    public async Task PostInteraction_PartnerInOpenChannel_StoresSubmissionAsOutsider() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        await fixture.AddPartnerListAsync(SlackFixture.Channel);

        HttpResponseMessage response = await fixture.PostClickAsync(SlackClick.Submit(SlackFixture.Partner, SlackFixture.PartnerTeam));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await fixture.MessagesAsync()).Single().Body, Does.Contain(Outsider));
    }

    [Test, Parallelizable]
    [Description("A colleague's click counts in a shared channel which is closed for messages.")]
    public async Task PostInteraction_ColleagueInClosedSharedChannel_StoresSubmission() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        await fixture.PostEventAsync(fixture.Message(), shared: true);
        Assert.That(await fixture.MessagesAsync(), Is.Empty);

        HttpResponseMessage response = await fixture.PostClickAsync(SlackClick.Submit());

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await fixture.MessagesAsync()).Single().Body, Is.EqualTo(Body("because")));
    }

    [Test, Parallelizable]
    [Description("A lookup which fails delivers nothing and answers 503, and the same click arrives once the lookup works.")]
    [TestCase("auth.test")]
    [TestCase("users.info")]
    [TestCase("conversations.info")]
    public async Task PostInteraction_FailedLookup_Returns503WithoutMessage(string method) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        await fixture.AddPartnerListAsync(SlackFixture.Channel);
        fixture.Slack.Fail(method, "fatal_error");
        Dictionary<string, object> click = SlackClick.Submit(SlackFixture.Partner, SlackFixture.PartnerTeam);

        HttpResponseMessage response = await fixture.PostClickAsync(click);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
        Assert.That(await fixture.MessagesAsync(), Is.Empty);
        fixture.Slack.Overrides.Clear();
        await fixture.PostClickAsync(click);
        Assert.That(await fixture.MessagesAsync(), Has.Count.EqualTo(1));
    }

    [Test, Parallelizable]
    [Description("Without a binding proved by the signing secret a click is answered 503.")]
    public async Task PostInteraction_NoBinding_Returns503WithoutMessage() {
        using SlackFixture fixture = await SlackFixture.CreateAsync(bind: false);

        HttpResponseMessage response = await fixture.PostClickAsync(SlackClick.Submit());

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
        Assert.That(await fixture.MessagesAsync(), Is.Empty);
    }

    [Test, Parallelizable]
    [Description("A database which cannot be reached answers a click 503.")]
    public async Task PostInteraction_DatabaseFailure_Returns503() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        await fixture.Database.Entities.DBClient.NonQueryAsync("DROP TABLE slackinbound");

        HttpResponseMessage response = await fixture.PostClickAsync(SlackClick.Submit());

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
    }

    [Test, Parallelizable]
    [Description("A request without a valid signature of the last five minutes over exactly this body is refused.")]
    [TestCase("other-secret")]
    [TestCase("expired")]
    [TestCase("altered")]
    public async Task PostInteraction_InvalidOrExpiredSignature_Returns401WithoutMessage(string fault) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        string body = SlackFixture.Form(SlackClick.Submit());
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        HttpResponseMessage response = await fixture.PostAsync(body, fault == "expired" ? now - 600 : now,
            fault == "other-secret" ? "another-secret" : SlackFixture.Secret,
            fault == "altered" ? SlackFixture.Form(SlackClick.Submit(reason: "other")) : null, true);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(await fixture.MessagesAsync(), Is.Empty);
    }

    [Test, Parallelizable]
    [Description("A signed body which holds no readable payload is a bad request.")]
    [TestCase("other=1")]
    [TestCase("payload=not-json")]
    [TestCase("payload=null")]
    public async Task PostInteraction_UnreadablePayload_Returns400(string body) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();

        HttpResponseMessage response = await fixture.PostAsync(body, interaction: true);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
    }

    [Test, Parallelizable]
    [Description("A body above one MiB is refused before its signature is checked.")]
    public async Task PostInteraction_OversizedBody_Returns413() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();

        HttpResponseMessage response = await fixture.PostAsync(new string(' ', 1024 * 1024 + 1), secret: "another-secret", interaction: true);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.RequestEntityTooLarge));
    }

    [Test, Parallelizable]
    [Description("The recipient reads a submission and its values through the metadata and activity routes, without capabilities.")]
    public async Task GetActivity_Submission_ReturnsValuesWithoutCapabilities() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        await fixture.PostClickAsync(SlackClick.Submit());
        long messageId = (await fixture.RecordsAsync()).Single().MessageId;
        string key = await fixture.Database.AddApiKeyAsync(fixture.RecipientId, SlackFixture.Pepper, "read");

        HttpResponseMessage activity = await fixture.GetAsync(Rest.Path(TestSetup.BaseUrl, "api/messages", messageId, "slack", "activity"), key);
        HttpResponseMessage listed = await fixture.GetAsync(Rest.PathQuery(
            new QueryParameters(new QueryParameter("messageId", messageId.ToString())), TestSetup.BaseUrl, "api/slack/inbox-messages"), key);

        Assert.That(activity.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        string body = await activity.Content.ReadAsStringAsync();
        Assert.That(body, Does.Contain("\"value\":\"because\""));
        Assert.That(body, Does.Not.Contain("synthetic-verification-token").And.Not.Contain("synthetic-response")
            .And.Not.Contain(SlackClick.Trigger));
        Assert.That(await listed.Content.ReadAsStringAsync(), Does.Contain("\"kind\":\"submission\""));
    }

    [Test, Parallelizable]
    [Description("Form fields named like capabilities stay in the activity view, while capabilities inside their values do not.")]
    public async Task GetActivity_FormFieldNamedLikeCapability_KeepsTheField() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        Dictionary<string, object> click = SlackClick.Submit();
        click["state"] = new Dictionary<string, object> {
            ["values"] = new Dictionary<string, object> {
                ["trigger_id"] = new Dictionary<string, object> {
                    ["token"] = new Dictionary<string, object> {
                        ["type"] = "file_input", ["response_url"] = "synthetic-element-url",
                        ["files"] = new object[] {
                            new Dictionary<string, object> { ["name"] = "kept-file", ["permalink_public"] = "synthetic-public-link" }
                        }
                    }
                }
            }
        };
        await fixture.PostClickAsync(click);
        long messageId = (await fixture.RecordsAsync()).Single().MessageId;
        string key = await fixture.Database.AddApiKeyAsync(fixture.RecipientId, SlackFixture.Pepper, "read");

        HttpResponseMessage activity = await fixture.GetAsync(Rest.Path(TestSetup.BaseUrl, "api/messages", messageId, "slack", "activity"), key);

        Assert.That(activity.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        string body = await activity.Content.ReadAsStringAsync();
        Assert.That(body, Does.Contain("\"trigger_id\":{\"token\":{").And.Contain("kept-file"));
        Assert.That(body, Does.Not.Contain("synthetic-public-link").And.Not.Contain("synthetic-element-url")
            .And.Not.Contain("synthetic-verification-token").And.Not.Contain(SlackClick.Trigger));
    }

    [Test, Parallelizable]
    [Description("Only the block and action names of the form are kept, so a capability elsewhere under a state field is removed.")]
    public async Task GetActivity_CapabilityUnderStateOutsideTheFormNames_IsRemoved() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        Dictionary<string, object> click = SlackClick.Submit();
        ((Dictionary<string, object>)click["state"])["response_url"] = "synthetic-state-url";
        ((Dictionary<string, object>)click["message"])["state"] = new Dictionary<string, object> {
            ["token"] = "synthetic-message-token",
            ["values"] = new Dictionary<string, object> {
                ["block"] = new Dictionary<string, object> { ["trigger_id"] = "synthetic-message-trigger" }
            }
        };
        await fixture.PostClickAsync(click);
        long messageId = (await fixture.RecordsAsync()).Single().MessageId;
        string key = await fixture.Database.AddApiKeyAsync(fixture.RecipientId, SlackFixture.Pepper, "read");

        HttpResponseMessage activity = await fixture.GetAsync(Rest.Path(TestSetup.BaseUrl, "api/messages", messageId, "slack", "activity"), key);

        Assert.That(activity.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        string body = await activity.Content.ReadAsStringAsync();
        Assert.That(body, Does.Contain("\"value\":\"because\""));
        Assert.That(body, Does.Not.Contain("synthetic-state-url").And.Not.Contain("synthetic-message-token")
            .And.Not.Contain("synthetic-message-trigger"));
    }

    [Test, Parallelizable]
    [Description("A reply to an event, which cannot be answered, is refused and sends nothing.")]
    public async Task PostReply_Event_IsRefused() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        Dictionary<string, object> envelope = SlackFixture.Envelope(new Dictionary<string, object> {
            ["type"] = "reaction_added", ["user"] = SlackFixture.Member, ["reaction"] = "wave", ["item_user"] = SlackFixture.BotUser,
            ["item"] = new Dictionary<string, object> { ["type"] = "message", ["channel"] = SlackFixture.Channel, ["ts"] = SlackClick.MessageTs }
        });
        envelope["event_id"] = "Ev0REACTION";
        await fixture.PostAsync(Json.WriteString(envelope));
        SlackInbound record = (await fixture.RecordsAsync()).Single();
        long messageId = record.MessageId;
        Assert.That(new object[] { record.Kind, record.Replyable }, Is.EqualTo(new object[] { "event", false }));
        string key = await fixture.Database.AddApiKeyAsync(fixture.RecipientId, SlackFixture.Pepper, "read", "write");

        HttpResponseMessage response = await fixture.SendAsync(HttpMethod.Post,
            Rest.Path(TestSetup.BaseUrl, "api/messages", messageId, "replies"), key,
            new StringContent(Json.WriteString(new Dictionary<string, object> { ["replyId"] = Guid.NewGuid().ToString("D"), ["body"] = "got it" }),
                Encoding.UTF8, "application/json"));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(fixture.Slack.Posts, Is.Empty);
        Assert.That(await fixture.DeliveriesAsync(), Is.Empty);
    }

    [Test, Parallelizable]
    [Description("A reply to a submission goes under the clicked message in a channel, into its thread, and flat in a direct message.")]
    [TestCase("C0OPEN", false, SlackClick.MessageTs)]
    [TestCase("C0OPEN", true, "1699999999.000001")]
    [TestCase("D0DIRECT", false, null)]
    public async Task PostReply_Submission_PostsByTheThreadRule(string channel, bool inThread, string? thread) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        fixture.Slack.Channels["D0DIRECT"] = new Dictionary<string, object> { ["is_member"] = true, ["is_im"] = true };
        Dictionary<string, object> click = SlackClick.Submit(channel: channel);
        if (inThread)
            ((Dictionary<string, object>)click["message"])["thread_ts"] = "1699999999.000001";
        await fixture.PostClickAsync(click);
        long messageId = (await fixture.RecordsAsync()).Single().MessageId;
        string key = await fixture.Database.AddApiKeyAsync(fixture.RecipientId, SlackFixture.Pepper, "read", "write");

        HttpResponseMessage response = await fixture.SendAsync(HttpMethod.Post,
            Rest.Path(TestSetup.BaseUrl, "api/messages", messageId, "replies"), key,
            new StringContent(Json.WriteString(new Dictionary<string, object> { ["replyId"] = Guid.NewGuid().ToString("D"), ["body"] = "got it" }),
                Encoding.UTF8, "application/json"));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
        Dictionary<string, object> posted = Json.Read<Dictionary<string, object>>(fixture.Slack.Posts.Single());
        Assert.That(posted["channel"], Is.EqualTo(channel));
        Assert.That(posted.GetValueOrDefault("thread_ts"), Is.EqualTo(thread));
    }
}
