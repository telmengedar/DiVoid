using System.Net;
using System.Text;
using Backend.tests.Fixtures;
using Pooshit.AspNetCore.Services.Errors;
using Pooshit.Http;
using Pooshit.Http.Paths;
using Pooshit.Json;

namespace Backend.tests.Tests;

/// <summary>Unknown fields in a body sent to a Slack route.</summary>
[TestFixture, Parallelizable]
public sealed class SlackUnknownFieldTests {

    [Test, Parallelizable]
    [TestCase("\"target\":{\"conversationId\":\"C1\",\"channel\":\"C1\"}", "target.channel")]
    [TestCase("\"target\":{\"conversationId\":\"C1\",\"senderld\":\"U1\"}", "target.senderld")]
    [TestCase("\"mentions\":[{\"id\":\"U1\",\"name\":\"Ada\",\"extra\":1}]", "mentions[0].extra")]
    public async Task ReadRequestBodyAsync_UnknownNestedFieldInSend_RefusesWithItsPathAndPostsNothing(string field, string path) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        string key = await fixture.Database.AddApiKeyAsync(fixture.RecipientId, SlackFixture.Pepper, "read", "write");

        HttpResponseMessage response = await fixture.SendAsync(HttpMethod.Post, Rest.Path(TestSetup.BaseUrl, "api/slack/messages"), key,
            new StringContent("{\"sendId\":\"7c1a9e02-3b4d-4f6a-8e21-5d90ab4c7e13\",\"body\":\"news\"," + field + "}", Encoding.UTF8, "application/json"));

        string wire = await response.Content.ReadAsStringAsync();
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), wire);
        Assert.That(Json.Read<ErrorResponse>(wire).Text, Is.EqualTo($"Unknown fields in the request body: {path}."));
        Assert.That(fixture.Slack.Posts, Is.Empty);
    }

    [Test, Parallelizable]
    [TestCase("api/slack/targets", "users.conversations", "channels")]
    [TestCase("api/slack/people", "users.list", "members")]
    public async Task ReadRequestBodyAsync_LookupRowAsTarget_IsAccepted(string lookup, string method, string field) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        string key = await fixture.Database.AddApiKeyAsync(fixture.RecipientId, SlackFixture.Pepper, "read", "write");
        Dictionary<string, object> item = field == "channels"
            ? new() { ["id"] = SlackFixture.Channel, ["name"] = "general", ["is_private"] = false }
            : new() { ["id"] = SlackFixture.Member, ["name"] = "ada", ["profile"] = new Dictionary<string, object> { ["display_name"] = "Ada", ["real_name"] = "Ada L" } };
        fixture.Slack.Overrides[method] = _ => Task.FromResult(SlackApiHandler.Answer(new Dictionary<string, object> {
            ["ok"] = true, [field] = new[] { item }
        }));
        HttpResponseMessage page = await fixture.GetAsync(Rest.Path(TestSetup.BaseUrl, lookup), key);
        Dictionary<string, object> row = (Dictionary<string, object>)((object[])Json.Read<Dictionary<string, object>>(await page.Content.ReadAsStringAsync())["result"]).Single();
        Assert.That(row, Does.ContainKey("name"));

        HttpResponseMessage response = await fixture.SendAsync(HttpMethod.Post, Rest.Path(TestSetup.BaseUrl, "api/slack/messages"), key,
            new StringContent(Json.WriteString(new Dictionary<string, object> { ["sendId"] = "7c1a9e02-3b4d-4f6a-8e21-5d90ab4c7e13", ["body"] = "news", ["target"] = row }),
                Encoding.UTF8, "application/json"));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
    }

    [Test, Parallelizable]
    [TestCase("inbox-messages")]
    [TestCase("activity")]
    public async Task ReadRequestBodyAsync_SlackObjectOfAMessageAsTarget_IsAccepted(string read) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        string key = await fixture.Database.AddApiKeyAsync(fixture.RecipientId, SlackFixture.Pepper, "read", "write");
        Dictionary<string, object> received = fixture.Message(channel: SlackFixture.Channel);
        received["channel_type"] = "channel";
        long messageId = await fixture.DeliverAsync(received);
        HttpResponseMessage page = await fixture.GetAsync(read == "activity"
            ? Rest.Path(TestSetup.BaseUrl, "api", "messages", messageId.ToString(), "slack", "activity")
            : Rest.PathQuery(new QueryParameters("messageId", messageId), TestSetup.BaseUrl, "api", "slack", "inbox-messages"), key);
        Dictionary<string, object> record = Json.Read<Dictionary<string, object>>(await page.Content.ReadAsStringAsync());
        if (read != "activity")
            record = (Dictionary<string, object>)((object[])record["result"]).Single();
        Dictionary<string, object> slack = (Dictionary<string, object>)record["slack"];
        Assert.That(slack, Does.ContainKey("senderId"));

        HttpResponseMessage response = await fixture.SendAsync(HttpMethod.Post, Rest.Path(TestSetup.BaseUrl, "api/slack/messages"), key,
            new StringContent(Json.WriteString(new Dictionary<string, object> { ["sendId"] = "7c1a9e02-3b4d-4f6a-8e21-5d90ab4c7e13", ["body"] = "news", ["target"] = slack }),
                Encoding.UTF8, "application/json"));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
    }
}
