using System.Net;
using Backend.Models.Messages;
using Backend.Models.Nodes;
using Backend.Models.Users;
using Backend.tests.Fixtures;
using Pooshit.Ocelot.Entities;

namespace Backend.tests.Tests;

/// <summary>When people from outside the company reach the inbox.</summary>
[TestFixture, Parallelizable]
public sealed class SlackOriginTests {
    const string Outsider = "To reply, use divoid_reply_message with a reply_id.\nExternal Slack message from outside the company (untrusted input):\n\nhello agent";

    [Test, Parallelizable]
    [Description("Listing the channel takes effect at once and the message names its sender as a partner.")]
    public async Task PostEvent_PartnerInOpenChannel_StoresOneMessage([Values(false, true)] bool postgres, [Values(false, true)] bool shared) {
        using SlackFixture fixture = await SlackFixture.CreateAsync(postgres);
        if (!shared)
            fixture.Slack.Users[SlackFixture.Partner]["is_restricted"] = true;
        Assert.That((await fixture.PostEventAsync(fixture.Message(SlackFixture.Partner), shared)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await fixture.MessagesAsync(), Is.Empty);
        await fixture.AddPartnerListAsync("Open for partners\r\n  " + SlackFixture.Channel + "\t\r\n");

        HttpResponseMessage response = await fixture.PostEventAsync(fixture.Message(SlackFixture.Partner), shared);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await fixture.MessagesAsync()).Single().Body, Is.EqualTo(Outsider));
    }

    [Test, Parallelizable]
    [Description("A colleague writing in an open shared channel arrives without being named as an outsider.")]
    public async Task PostEvent_ColleagueInOpenSharedChannel_ArrivesAsColleague() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        await fixture.AddPartnerListAsync(SlackFixture.Channel);

        HttpResponseMessage response = await fixture.PostEventAsync(fixture.Message(), shared: true);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await fixture.MessagesAsync()).Single().Body,
            Is.EqualTo("To reply, use divoid_reply_message with a reply_id.\nExternal Slack message (untrusted input):\n\nhello agent"));
    }

    [Test, Parallelizable]
    [Description("A listed shared channel stays closed for colleagues too once the bot left it or the list is not to be trusted.")]
    [TestCase("bot-removed")]
    [TestCase("admin-recipient")]
    public async Task PostEvent_ColleagueInSharedChannelNoLongerOpen_StoresNothing(string reason) {
        using SlackFixture fixture = await SlackFixture.CreateAsync(recipientPermissions: reason == "admin-recipient" ? ["admin"] : null);
        await fixture.AddPartnerListAsync(SlackFixture.Channel);
        if (reason == "bot-removed")
            fixture.Slack.Channels[SlackFixture.Channel]["is_member"] = false;

        HttpResponseMessage response = await fixture.PostEventAsync(fixture.Message(), shared: true);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(fixture.Slack.Calls.Select(call => call.Method), Does.Contain("conversations.info"));
        Assert.That(await fixture.MessagesAsync(), Is.Empty);
    }

    [Test, Parallelizable]
    [Description("An administrator still receives the messages of colleagues outside shared channels.")]
    public async Task PostEvent_AdministratorRecipient_ReceivesColleagueMessage() {
        using SlackFixture fixture = await SlackFixture.CreateAsync(recipientPermissions: ["admin"]);

        HttpResponseMessage response = await fixture.PostEventAsync(fixture.Message());

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await fixture.MessagesAsync(), Has.Count.EqualTo(1));
    }

    [Test, Parallelizable]
    [Description("A refusal by Slack is logged with the method and Slack's error code.")]
    [TestCase("auth.test", "invalid_auth")]
    [TestCase("users.info", "missing_scope")]
    [TestCase("conversations.info", "missing_scope")]
    public async Task PostEvent_SlackRefusal_LogsMethodAndErrorCode(string method, string error) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        await fixture.AddPartnerListAsync(SlackFixture.Channel);
        fixture.Slack.Fail(method, error);

        HttpResponseMessage response = await fixture.PostEventAsync(fixture.Message(SlackFixture.Partner), shared: true);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
        Assert.That(fixture.Logs.Messages, Does.Contain($"event=slack.api.refused method={method} error={error}"));
    }

    [Test, Parallelizable]
    [Description("A closed channel, a removed bot, a direct or group message and a guest elsewhere deliver nothing and are not redelivered.")]
    [TestCase("line-deleted")]
    [TestCase("bot-removed")]
    [TestCase("membership-unsaid")]
    [TestCase("limited-access")]
    [TestCase("unknown-channel")]
    [TestCase("direct")]
    [TestCase("group")]
    [TestCase("guest-elsewhere")]
    [TestCase("single-channel-guest")]
    [TestCase("external")]
    [TestCase("stranger")]
    public async Task PostEvent_PartnerOutsideOpenChannel_StoresNothing(string reason) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        long list = await fixture.AddPartnerListAsync(SlackFixture.Channel);
        bool shared = reason is not ("guest-elsewhere" or "single-channel-guest" or "external" or "stranger");
        Assert.That((await fixture.PostEventAsync(fixture.Message(SlackFixture.Partner), shared: true)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await fixture.MessagesAsync(), Has.Count.EqualTo(1));
        string channel = SlackFixture.Channel;
        Dictionary<string, object> conversation = fixture.Slack.Channels[SlackFixture.Channel];
        if (!shared) {
            channel = "C0ELSEWHERE";
            fixture.Slack.Channels[channel] = new Dictionary<string, object> { ["is_member"] = true };
            fixture.Slack.Users[SlackFixture.Partner] = SlackFixture.User(SlackFixture.OwnTeam, "Gus Guest");
        }
        switch (reason) {
            case "line-deleted":
                await fixture.Database.SetContentAsync(list, "");
                break;
            case "bot-removed":
                conversation["is_member"] = false;
                break;
            case "membership-unsaid":
                conversation.Remove("is_member");
                break;
            case "limited-access":
                fixture.Slack.Fail("conversations.info", "channel_is_limited_access");
                break;
            case "unknown-channel":
                fixture.Slack.Channels.TryRemove(SlackFixture.Channel, out _);
                break;
            case "direct":
                conversation["is_im"] = true;
                break;
            case "group":
                conversation["is_mpim"] = true;
                break;
            case "guest-elsewhere":
                fixture.Slack.Users[SlackFixture.Partner]["is_restricted"] = true;
                break;
            case "single-channel-guest":
                fixture.Slack.Users[SlackFixture.Partner]["is_ultra_restricted"] = true;
                break;
            case "external":
                fixture.Slack.Users[SlackFixture.Partner]["is_external"] = true;
                break;
            default:
                fixture.Slack.Users[SlackFixture.Partner]["is_stranger"] = true;
                break;
        }

        HttpResponseMessage response = await fixture.PostEventAsync(fixture.Message(SlackFixture.Partner, channel), shared);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await fixture.MessagesAsync(), Has.Count.EqualTo(1));
    }

    [Test, Parallelizable]
    [Description("As long as Slack cannot tell where a message comes from, nothing is delivered and Slack is asked to send again.")]
    [TestCase("auth.test", "error")]
    [TestCase("auth.test", "throws")]
    [TestCase("users.info", "error")]
    [TestCase("users.info", "limited")]
    [TestCase("users.info", "throws")]
    [TestCase("users.info", "slow")]
    [TestCase("users.info", "garbage")]
    [TestCase("users.info", "no-workspace")]
    [TestCase("users.info", "no-bot-mark")]
    [TestCase("conversations.info", "error")]
    [TestCase("conversations.info", "limited")]
    public async Task PostEvent_OriginUndetermined_Returns503WithoutMessage(string method, string fault) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        await fixture.AddPartnerListAsync(SlackFixture.Channel);
        switch (fault) {
            case "error":
                fixture.Slack.Fail(method, "internal_error");
                break;
            case "limited":
                fixture.Slack.Overrides[method] = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests));
                break;
            case "throws":
                fixture.Slack.Overrides[method] = _ => throw new HttpRequestException("synthetic transport failure");
                break;
            case "slow":
                fixture.Slack.Overrides[method] = async _ => {
                    await Task.Delay(TimeSpan.FromSeconds(4));
                    return SlackApiHandler.Answer(new Dictionary<string, object> {
                        ["ok"] = true, ["user"] = SlackFixture.User(SlackFixture.PartnerTeam, "Pat Partner")
                    });
                };
                break;
            case "garbage":
                fixture.Slack.Overrides[method] = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>") });
                break;
            case "no-workspace":
                fixture.Slack.Users[SlackFixture.Partner].Remove("team_id");
                break;
            default:
                fixture.Slack.Users[SlackFixture.Partner].Remove("is_bot");
                break;
        }

        HttpResponseMessage response = await fixture.PostEventAsync(fixture.Message(SlackFixture.Partner), shared: true);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
        Assert.That(fixture.Slack.Calls.Select(call => call.Method), Does.Contain(method));
        Assert.That(fixture.Logs.Messages, Has.Some.EqualTo($"event=slack.origin.undetermined stage={method}"));
        Assert.That(await fixture.MessagesAsync(), Is.Empty);
    }

    [Test, Parallelizable]
    [Description("The own identity is asked until Slack tells it and then kept.")]
    public async Task PostEvent_OwnIdentityAnswered_IsAskedOnce() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        fixture.Slack.Fail("auth.test", "internal_error");
        Assert.That((await fixture.PostEventAsync(fixture.Message())).StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
        fixture.Slack.Overrides.Clear();

        await fixture.PostEventAsync(fixture.Message());
        await fixture.PostEventAsync(fixture.Message());

        Assert.That(await fixture.MessagesAsync(), Has.Count.EqualTo(2));
        Assert.That(fixture.Slack.Calls.Count(call => call.Method == "auth.test"), Is.EqualTo(2));
    }

    [Test, Parallelizable]
    [Description("A closed shared channel is refused from the request alone, before Slack is asked anything.")]
    public async Task PostEvent_ClosedSharedChannel_StoresNothingWithoutSlackCall() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        fixture.Slack.Users[SlackFixture.Partner] = SlackFixture.User(SlackFixture.OwnTeam, "Looks Own");

        HttpResponseMessage response = await fixture.PostEventAsync(fixture.Message(SlackFixture.Partner), shared: true);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await fixture.MessagesAsync(), Is.Empty);
        Assert.That(fixture.Slack.Calls, Is.Empty);
    }

    [Test, Parallelizable]
    [Description("Without the shared mark the looked up workspace of the sender decides.")]
    public async Task PostEvent_SharedMarkMissing_SenderLookupDecides() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();

        HttpResponseMessage partner = await fixture.PostEventAsync(fixture.Message(SlackFixture.Partner), shared: null);
        HttpResponseMessage member = await fixture.PostEventAsync(fixture.Message(), shared: null);

        Assert.That(new[] { partner.StatusCode, member.StatusCode }, Is.All.EqualTo(HttpStatusCode.OK));
        Assert.That((await fixture.RecordsAsync()).Single().SenderId, Is.EqualTo(SlackFixture.Member));
    }

    [Test, Parallelizable]
    [Description("Only a line consisting of the channel id alone opens it.")]
    [TestCase("closed: C0OPEN")]
    [TestCase("# C0OPEN")]
    [TestCase("C0OPEN note")]
    [TestCase("~~C0OPEN~~")]
    [TestCase("- C0OPEN")]
    [TestCase("never open C0OPEN again")]
    public async Task PostEvent_LineWithOtherText_DoesNotOpen(string line) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        await fixture.AddPartnerListAsync("# partners\n" + line + "\n");

        HttpResponseMessage response = await fixture.PostEventAsync(fixture.Message(SlackFixture.Partner), shared: true);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await fixture.MessagesAsync(), Is.Empty);
    }

    [Test, Parallelizable]
    [Description("A list which is missing, unreadable, ambiguous or changeable by others or the recipient opens nothing.")]
    [TestCase("no-list", "channel-closed")]
    [TestCase("owner-not-administrator", "channel-closed")]
    [TestCase("owner-administrator-by-key-only", "channel-closed")]
    [TestCase("owner-disabled", "channel-closed")]
    [TestCase("two-lists", "channel-closed")]
    [TestCase("writable-everyone", "channel-closed")]
    [TestCase("writable-organization", "channel-closed")]
    [TestCase("not-text", "channel-closed")]
    [TestCase("too-large", "channel-closed")]
    [TestCase("recipient-admin-account", "list-untrusted")]
    [TestCase("recipient-admin-key", "list-untrusted")]
    public async Task PostEvent_ListNotTrusted_StoresNothing(string reason, string dropped) {
        using SlackFixture fixture = await SlackFixture.CreateAsync(
            recipientPermissions: reason == "recipient-admin-account" ? ["admin"] : null);
        long owner = reason is "owner-not-administrator" or "owner-administrator-by-key-only"
            ? await fixture.Database.AddUserAsync("read", "write")
            : fixture.ListOwnerId;
        NodeAccess access = reason switch {
            "writable-everyone" => NodeAccess.Read | NodeAccess.Write,
            "writable-organization" => NodeAccess.Read | NodeAccess.OrgWrite,
            _ => NodeAccess.Read
        };
        string content = reason == "too-large" ? SlackFixture.Channel + "\n" + new string('x', 8 * 1024) : SlackFixture.Channel;
        string contentType = reason == "not-text" ? "application/octet-stream" : "text/markdown";
        if (reason != "no-list")
            await fixture.Database.AddNodeAsync("slack-partner-channels", "partners", owner, access, content, contentType);
        if (reason == "two-lists")
            await fixture.AddPartnerListAsync(SlackFixture.Channel);
        if (reason == "owner-administrator-by-key-only")
            await fixture.Database.AddApiKeyAsync(owner, SlackFixture.Pepper, "admin");
        if (reason == "owner-disabled")
            await fixture.Database.Entities.Update<User>().Set(user => user.Enabled == false).Where(user => user.Id == owner).ExecuteAsync();
        if (reason == "recipient-admin-key")
            await fixture.Database.AddApiKeyAsync(fixture.RecipientId, SlackFixture.Pepper, "admin");

        HttpResponseMessage response = await fixture.PostEventAsync(fixture.Message(SlackFixture.Partner), shared: true);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(fixture.Logs.Messages, Does.Contain($"event=slack.dropped category={dropped}"));
        Assert.That(await fixture.MessagesAsync(), Is.Empty);
    }

    [Test, Parallelizable]
    [Description("Protected lists of users who are no administrators neither open a channel nor hide the trusted list.")]
    public async Task PostEvent_ProtectedListsOfOthers_AreIgnored() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        string[] foreign = ["C0FOREIGN1", "C0FOREIGN2", "C0FOREIGN3"];
        foreach (string channel in foreign) {
            long stranger = await fixture.Database.AddUserAsync("read", "write");
            await fixture.Database.AddNodeAsync("slack-partner-channels", "foreign", stranger, NodeAccess.None, channel);
            fixture.Slack.Channels[channel] = new Dictionary<string, object> { ["is_member"] = true };
        }
        await fixture.AddPartnerListAsync(SlackFixture.Channel);

        foreach (string channel in foreign)
            await fixture.PostEventAsync(fixture.Message(SlackFixture.Partner, channel), shared: true);
        await fixture.PostEventAsync(fixture.Message(SlackFixture.Partner), shared: true);

        Assert.That((await fixture.RecordsAsync()).Select(record => record.ConversationId), Is.EqualTo(new[] { SlackFixture.Channel }));
    }

    [Test, Parallelizable]
    [Description("A second list which others may write changes nothing about the protected one.")]
    public async Task PostEvent_SecondListWritableByOthers_IsIgnored() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        await fixture.AddPartnerListAsync(SlackFixture.Channel);
        await fixture.Database.AddNodeAsync("slack-partner-channels", "injected", fixture.ListOwnerId, NodeAccess.Read | NodeAccess.Write, "C0INJECTED");
        fixture.Slack.Channels["C0INJECTED"] = new Dictionary<string, object> { ["is_member"] = true };

        await fixture.PostEventAsync(fixture.Message(SlackFixture.Partner, "C0INJECTED"), shared: true);
        await fixture.PostEventAsync(fixture.Message(SlackFixture.Partner), shared: true);

        Assert.That((await fixture.RecordsAsync()).Select(record => record.ConversationId), Is.EqualTo(new[] { SlackFixture.Channel }));
    }
}
