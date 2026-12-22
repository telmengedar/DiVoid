using System.Net;
using System.Text;
using Backend.Models.Messages;
using Backend.Modules;
using Backend.tests.Fixtures;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Pooshit.Http.Paths;
using Pooshit.Json;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Schemas;

namespace Backend.tests.Tests;

/// <summary>Which channel answers when both are enabled.</summary>
[TestFixture, Parallelizable]
public sealed class SlackTeamsReplyTests {
    const string Bot = "4d9530dd-a8f0-4c36-af2f-aa8d3fdaec7c";
    const string TeamsConnectorCall = "";

    [Test, Parallelizable]
    [Description("A reply to a Slack message is posted to Slack and a reply to a Teams message to Teams, under one route.")]
    public async Task PostReply_TwoChannelsEnabled_ReachesDeliveringChannel() {
        using SlackFixture fixture = await BothChannelsAsync();
        long slack = await fixture.DeliverAsync(fixture.Message());
        long teams = await TeamsOriginAsync(fixture);
        fixture.Slack.Overrides[TeamsConnectorCall] = _ => Task.FromResult(SlackApiHandler.Answer(
            new Dictionary<string, object> { ["id"] = "teams-reply" }));
        string key = await fixture.Database.AddApiKeyAsync(fixture.RecipientId, SlackFixture.Pepper, "read", "write");

        Dictionary<string, object> answeredTeams = await Reply(fixture, teams, key);
        int postedForTeams = fixture.Slack.Posts.Length;
        Dictionary<string, object> answeredSlack = await Reply(fixture, slack, key);

        Assert.That(new[] { answeredTeams["transport"], answeredTeams["state"], answeredTeams["outboundActivityId"] },
            Is.EqualTo(new object[] { "teams", "sent", "teams-reply" }));
        Assert.That(postedForTeams, Is.Zero);
        Assert.That(new[] { answeredSlack["transport"], answeredSlack["outboundActivityId"] },
            Is.EqualTo(new object[] { "slack", SlackApiHandler.PostedTs }));
        Assert.That(fixture.Slack.Posts, Has.Length.EqualTo(1));
        Assert.That(fixture.Slack.Calls.Count(call => call.Method == TeamsConnectorCall), Is.EqualTo(1));
    }

    [Test, Parallelizable]
    [Description("Blocks are refused for a Teams message and reach neither platform.")]
    public async Task PostReply_BlockKitForTeamsMessage_IsRefused() {
        using SlackFixture fixture = await BothChannelsAsync();
        long teams = await TeamsOriginAsync(fixture);
        string key = await fixture.Database.AddApiKeyAsync(fixture.RecipientId, SlackFixture.Pepper, "read", "write");

        HttpResponseMessage response = await fixture.SendAsync(HttpMethod.Post,
            Rest.Path(TestSetup.BaseUrl, "api/messages", teams, "replies"), key,
            new StringContent(Json.WriteString(new Dictionary<string, object> {
                ["replyId"] = Guid.NewGuid().ToString("D"), ["format"] = "blockKit",
                ["card"] = new Dictionary<string, object> {
                    ["blocks"] = new object[] { new Dictionary<string, object> { ["type"] = "divider" } }, ["text"] = "answer"
                }
            }), Encoding.UTF8, "application/json"));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), await response.Content.ReadAsStringAsync());
        Assert.That(Json.Read<Dictionary<string, object>>(await response.Content.ReadAsStringAsync())["code"], Is.EqualTo("invalid-body"));
        Assert.That(fixture.Slack.Calls, Is.Empty);
    }

    static async Task<SlackFixture> BothChannelsAsync() {
        SlackFixture fixture = await SlackFixture.CreateAsync(overrides: new Dictionary<string, string?> {
            ["Teams:Enabled"] = "true",
            ["AzureAd:ClientId"] = Bot,
            ["AzureAd:ClientCredentials:0:SourceType"] = "ClientSecret",
            ["AzureAd:ClientCredentials:0:ClientSecret"] = "synthetic-fixture-secret"
        }, configureServices: services => services.ConfigureAll<HttpClientFactoryOptions>(options =>
            options.HttpMessageHandlerBuilderActions.Add(builder => {
                if (builder.Name == nameof(Microsoft.Teams.Core.ConversationClient))
                    builder.AdditionalHandlers.Clear();
            })));
        await new TeamsModule().CreateSchemaAsync(new SchemaService(fixture.Database.Entities.DBClient), null,
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Teams:Enabled"] = "true" }).Build());
        return fixture;
    }

    static async Task<Dictionary<string, object>> Reply(SlackFixture fixture, long messageId, string key) {
        HttpResponseMessage response = await fixture.SendAsync(HttpMethod.Post,
            Rest.Path(TestSetup.BaseUrl, "api/messages", messageId, "replies"), key,
            new StringContent(Json.WriteString(new Dictionary<string, object> { ["replyId"] = Guid.NewGuid().ToString("D"), ["body"] = "answer" }),
                Encoding.UTF8, "application/json"));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
        return Json.Read<Dictionary<string, object>>(await response.Content.ReadAsStringAsync());
    }

    static async Task<long> TeamsOriginAsync(SlackFixture fixture) {
        long messageId = await fixture.Database.Entities.Insert<Message>()
            .Columns(message => message.AuthorId, message => message.RecipientId, message => message.Subject, message => message.Body,
                message => message.CreatedAt)
            .Values(0, fixture.RecipientId, "teams", "teams", DateTime.UtcNow).ReturnID().ExecuteAsync();
        await fixture.Database.Entities.Insert<TeamsMessageOrigin>()
            .Columns(row => row.MessageId, row => row.DedupKey, row => row.RecipientId, row => row.BotAppId, row => row.TenantId,
                row => row.ServiceUrl, row => row.ConversationId, row => row.ActivityId, row => row.BotId, row => row.SenderId)
            .Values(messageId, "dedup", fixture.RecipientId, Bot, "51a42af7-86b3-47ac-b238-e73478da4e71",
                "https://smba.trafficmanager.net/emea/", "conversation", "teams-activity", "bot", "sender")
            .ExecuteAsync();
        return messageId;
    }
}
