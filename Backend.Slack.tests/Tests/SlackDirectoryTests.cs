using System.Net;
using Backend.tests.Fixtures;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Pooshit.Http.Paths;
using Pooshit.Json;

namespace Backend.tests.Tests;

/// <summary>The people and conversations a sender can look up.</summary>
[TestFixture, Parallelizable]
public sealed class SlackDirectoryTests {
    static async Task<string> Key(SlackFixture fixture) =>
        await fixture.Database.AddApiKeyAsync(fixture.RecipientId, SlackFixture.Pepper, "read");

    static string Targets() => Rest.Path(TestSetup.BaseUrl, "api/slack/targets");

    static string People() => Rest.Path(TestSetup.BaseUrl, "api/slack/people");

    static void Lists(SlackFixture fixture, string method, string field, string next, params Dictionary<string, object>[] items) =>
        fixture.Slack.Overrides[method] = _ => Task.FromResult(SlackApiHandler.Answer(new Dictionary<string, object> {
            ["ok"] = true, [field] = items,
            ["response_metadata"] = new Dictionary<string, object> { ["next_cursor"] = next }
        }));

    static async Task<Dictionary<string, object>> Read(HttpResponseMessage response) =>
        Json.Read<Dictionary<string, object>>(await response.Content.ReadAsStringAsync());

    static Dictionary<string, object>[] Items(Dictionary<string, object> page) =>
        ((object[])page["result"]).Cast<Dictionary<string, object>>().ToArray();

    static Dictionary<string, string> Query(SlackFixture fixture, string method) =>
        fixture.Slack.Calls.Single(call => call.Method == method).Query.Split('&')
            .Select(pair => pair.Split('=', 2))
            .ToDictionary(pair => pair[0], pair => Uri.UnescapeDataString(pair[1]));

    [Test, Parallelizable]
    [Description("The conversations the bot is in are listed with their kind, a direct message with its person.")]
    public async Task GetTargets_EveryKind_IsNamed() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        Lists(fixture, "users.conversations", "channels", "",
            new Dictionary<string, object> { ["id"] = "C0PUBLIC", ["name"] = "general", ["is_private"] = false },
            new Dictionary<string, object> { ["id"] = "C0PRIVATE", ["name"] = "secret", ["is_private"] = true },
            new Dictionary<string, object> { ["id"] = "G0GROUP", ["name"] = "mpdm-a--b-1", ["is_mpim"] = true, ["is_private"] = true },
            new Dictionary<string, object> { ["id"] = "D0DIRECT", ["is_im"] = true, ["user"] = SlackFixture.Member });

        HttpResponseMessage response = await fixture.GetAsync(Targets(), await Key(fixture));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
        Dictionary<string, object> page = await Read(response);
        Assert.That(Items(page).Select(item => $"{item["conversationId"]} {item["type"]} {item.GetValueOrDefault("name")} {item.GetValueOrDefault("userId")}"),
            Is.EqualTo(new[] {
                "C0PUBLIC public_channel general ", "C0PRIVATE private_channel secret ", "G0GROUP mpim mpdm-a--b-1 ",
                "D0DIRECT im  " + SlackFixture.Member
            }));
        Assert.That(page.GetValueOrDefault("continue"), Is.Null);
        Dictionary<string, string> query = Query(fixture, "users.conversations");
        Assert.That(new[] { query["types"], query["exclude_archived"], query["limit"] },
            Is.EqualTo(new[] { "public_channel,private_channel,mpim,im", "true", "50" }));
        Assert.That(query.ContainsKey("cursor"), Is.False);
    }

    [Test, Parallelizable]
    [Description("Deactivated accounts, bots and Slackbot are no people to write to; guests and members are listed with their names.")]
    public async Task GetPeople_DeactivatedAndBots_AreLeftOut() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        Lists(fixture, "users.list", "members", "",
            new Dictionary<string, object> {
                ["id"] = "U0ADA", ["name"] = "ada", ["real_name"] = "Ada Member", ["is_bot"] = false, ["deleted"] = false,
                ["profile"] = new Dictionary<string, object> { ["display_name"] = "Ada" }
            },
            new Dictionary<string, object> { ["id"] = "U0GONE", ["deleted"] = true, ["is_bot"] = false },
            new Dictionary<string, object> { ["id"] = "U0APPBOT", ["is_bot"] = true },
            new Dictionary<string, object> { ["id"] = "USLACKBOT", ["is_bot"] = false },
            new Dictionary<string, object> {
                ["id"] = "U0GUEST", ["name"] = "gus", ["is_restricted"] = true,
                ["profile"] = new Dictionary<string, object> { ["real_name"] = "Gus Guest" }
            });

        HttpResponseMessage response = await fixture.GetAsync(People(), await Key(fixture));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
        Dictionary<string, object>[] items = Items(await Read(response));
        Assert.That(items.Select(item => item["userId"]), Is.EqualTo(new[] { "U0ADA", "U0GUEST" }));
        Assert.That(new[] { items[0]["name"], items[0]["displayName"], items[0]["realName"] },
            Is.EqualTo(new object[] { "ada", "Ada", "Ada Member" }));
        Assert.That(items[1].GetValueOrDefault("realName"), Is.EqualTo("Gus Guest"));
    }

    [Test, Parallelizable]
    [Description("Slack's cursor is handed out as it is and passed back unharmed, and the page size is capped.")]
    [TestCase("api/slack/targets", "users.conversations", "channels", "1000", "500")]
    [TestCase("api/slack/people", "users.list", "members", "1000", "500")]
    [TestCase("api/slack/people", "users.list", "members", "0", "50")]
    public async Task GetTargets_CursorAndCount_ArePassedThrough(string route, string method, string field, string count, string limit) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        const string cursor = "dXNl+cjp/U0&x=";
        Lists(fixture, method, field, cursor);
        string key = await Key(fixture);

        HttpResponseMessage response = await fixture.GetAsync(Rest.PathQuery(
            new QueryParameters(new QueryParameter("count", count),new QueryParameter("continue", cursor)),
            TestSetup.BaseUrl, route), key);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
        Assert.That((await Read(response))["continue"], Is.EqualTo(cursor));
        Dictionary<string, string> query = Query(fixture, method);
        Assert.That(new[] { query["cursor"], query["limit"] }, Is.EqualTo(new[] { cursor, limit }));
    }

    [Test, Parallelizable]
    [Description("A rate limited list hands Slack's waiting time to the caller.")]
    [TestCase("api/slack/targets", "users.conversations")]
    [TestCase("api/slack/people", "users.list")]
    public async Task GetTargets_RateLimited_Returns429WithRetryAfter(string route, string method) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        fixture.Slack.Overrides[method] = _ => {
            HttpResponseMessage limited = new(HttpStatusCode.TooManyRequests);
            limited.Headers.Add("Retry-After", "30");
            return Task.FromResult(limited);
        };

        HttpResponseMessage response = await fixture.GetAsync(Rest.Path(TestSetup.BaseUrl, route), await Key(fixture));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.TooManyRequests), await response.Content.ReadAsStringAsync());
        Dictionary<string, object> error = await Read(response);
        Assert.That(new[] { error["code"], error.GetValueOrDefault("slackCode"), error.GetValueOrDefault("retryAfter") },
            Is.EqualTo(new object[] { "slack_rate_limited", "ratelimited", 30L }));
    }

    [Test, Parallelizable]
    [Description("A list call Slack gives no answer to is an error, not an empty list.")]
    [TestCase("api/slack/targets", "users.conversations")]
    [TestCase("api/slack/people", "users.list")]
    public async Task GetTargets_ConnectionLost_Returns502(string route, string method) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        fixture.Slack.Overrides[method] = _ => throw new HttpRequestException("connection lost");

        HttpResponseMessage response = await fixture.GetAsync(Rest.Path(TestSetup.BaseUrl, route), await Key(fixture));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadGateway), await response.Content.ReadAsStringAsync());
        Assert.That((await Read(response))["code"], Is.EqualTo("slack_unavailable"));
    }

    [Test, Parallelizable]
    [Description("A list call is given up after five seconds.")]
    [TestCase("api/slack/targets", "users.conversations")]
    [TestCase("api/slack/people", "users.list")]
    public async Task GetTargets_SlackStaysSilent_Returns502AfterTheLimit(string route, string method) {
        SlackDeadlineClock clock = new();
        using SlackFixture fixture = await SlackFixture.CreateAsync(configureServices: services => {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(clock);
        });
        string key = await Key(fixture);
        TaskCompletionSource arrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<HttpResponseMessage> silence = new();
        fixture.Slack.Overrides[method] = _ => {
            arrived.TrySetResult();
            return silence.Task;
        };

        Task<HttpResponseMessage> pending = fixture.GetAsync(Rest.Path(TestSetup.BaseUrl, route), key);
        await arrived.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.That(clock.Fire(TimeSpan.FromSeconds(5)), Is.EqualTo(1));
        HttpResponseMessage response = await pending.WaitAsync(TimeSpan.FromSeconds(10));
        silence.TrySetCanceled();

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadGateway), await response.Content.ReadAsStringAsync());
        Assert.That((await Read(response))["code"], Is.EqualTo("slack_unavailable"));
    }

    [Test, Parallelizable]
    [Description("A list Slack does not answer is an error with Slack's code, not an empty list.")]
    [TestCase("api/slack/targets", "users.conversations")]
    [TestCase("api/slack/people", "users.list")]
    public async Task GetTargets_SlackRefuses_Returns502(string route, string method) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        fixture.Slack.Fail(method, "missing_scope");

        HttpResponseMessage response = await fixture.GetAsync(Rest.Path(TestSetup.BaseUrl, route), await Key(fixture));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadGateway));
        Dictionary<string, object> error = await Read(response);
        Assert.That(new[] { error["code"], error["slackCode"] }, Is.EqualTo(new object[] { "slack_unavailable", "missing_scope" }));
    }
}
