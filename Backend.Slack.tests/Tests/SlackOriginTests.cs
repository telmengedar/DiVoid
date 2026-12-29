using System.Net;
using System.Text;
using Backend.Models.Messages;
using Backend.Models.Nodes;
using Backend.Models.Users;
using Backend.tests.Fixtures;
using Pooshit.Http.Paths;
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
        await fixture.SetPartnersAsync("C0ELSE", SlackFixture.Channel);

        HttpResponseMessage response = await fixture.PostEventAsync(fixture.Message(SlackFixture.Partner), shared);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await fixture.MessagesAsync()).Single().Body, Is.EqualTo(Outsider));
    }

    [Test, Parallelizable]
    [Description("A colleague writing in an open shared channel arrives without being named as an outsider.")]
    public async Task PostEvent_ColleagueInOpenSharedChannel_ArrivesAsColleague() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        await fixture.SetPartnersAsync(SlackFixture.Channel);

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
        await fixture.SetPartnersAsync(SlackFixture.Channel);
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
        await fixture.SetPartnersAsync(SlackFixture.Channel);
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
        await fixture.SetPartnersAsync(SlackFixture.Channel);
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
                await fixture.SetPartnersAsync();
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
        await fixture.SetPartnersAsync(SlackFixture.Channel);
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
    [Description("A channel setting which does not name the channel, or recipient rights which could change it, open nothing.")]
    [TestCase("not-set", "channel-closed")]
    [TestCase("empty", "channel-closed")]
    [TestCase("other-channel", "channel-closed")]
    [TestCase("former-node-only", "channel-closed")]
    [TestCase("recipient-admin-account", "list-untrusted")]
    [TestCase("recipient-admin-key", "list-untrusted")]
    public async Task PostEvent_ChannelNotOpen_StoresNothing(string reason, string dropped) {
        using SlackFixture fixture = await SlackFixture.CreateAsync(
            recipientPermissions: reason == "recipient-admin-account" ? ["admin"] : null);
        if (reason == "empty")
            await fixture.SetPartnersAsync();
        if (reason == "other-channel")
            await fixture.SetPartnersAsync("C0OPENED");
        if (reason == "former-node-only")
            await fixture.Database.AddNodeAsync("slack-partner-channels", "partners", fixture.AdministratorId, NodeAccess.Read, SlackFixture.Channel);
        if (reason.StartsWith("recipient-"))
            await fixture.SetPartnersAsync(SlackFixture.Channel);
        if (reason == "recipient-admin-key")
            await fixture.Database.AddApiKeyAsync(fixture.RecipientId, SlackFixture.Pepper, "admin");

        HttpResponseMessage response = await fixture.PostEventAsync(fixture.Message(SlackFixture.Partner), shared: true);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(fixture.Logs.Messages, Does.Contain($"event=slack.dropped category={dropped}"));
        Assert.That(await fixture.MessagesAsync(), Is.Empty);
    }

    [Test, Parallelizable]
    [Description("A channel setting stored over the settings endpoint opens the channel, and deleting it closes it.")]
    public async Task PostEvent_ChannelsSetOverTheEndpoint_OpensOnlyWhileSet() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        string administrator = await fixture.Database.AddApiKeyAsync(fixture.AdministratorId, SlackFixture.Pepper, "admin", "read", "write");
        string address = Rest.Path(TestSetup.BaseUrl, "api/settings", SlackFixture.PartnerSetting);

        HttpResponseMessage set = await fixture.SendAsync(HttpMethod.Put, address, administrator,
            new StringContent("{\"value\":[\"" + SlackFixture.Channel + "\"]}", Encoding.UTF8, "application/json"));
        await fixture.PostEventAsync(fixture.Message(SlackFixture.Partner), shared: true);
        int open = (await fixture.MessagesAsync()).Count;
        HttpResponseMessage removed = await fixture.SendAsync(HttpMethod.Delete, address, administrator);
        await fixture.PostEventAsync(fixture.Message(SlackFixture.Partner), shared: true);

        Assert.That(new[] { set.StatusCode, removed.StatusCode }, Is.All.EqualTo(HttpStatusCode.OK));
        Assert.That(open, Is.EqualTo(1));
        Assert.That(await fixture.MessagesAsync(), Has.Count.EqualTo(1));
    }

    [Test, Parallelizable]
    [Description("A stored channel value which can not be read is an error, so Slack sends the event again.")]
    public async Task PostEvent_StoredChannelsUnreadable_Returns500() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        await fixture.Database.SetSettingAsync(SlackFixture.PartnerSetting, "garbage");

        HttpResponseMessage response = await fixture.PostEventAsync(fixture.Message(SlackFixture.Partner), shared: true);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.InternalServerError));
        Assert.That(await fixture.MessagesAsync(), Is.Empty);
    }
}
