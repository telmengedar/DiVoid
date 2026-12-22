using System.Net;
using Backend.Models.Nodes;
using Backend.Modules;
using Backend.Services.Slack;
using Backend.tests.Fixtures;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Pooshit.Http.Paths;
using Pooshit.Ocelot.Entities;

namespace Backend.tests.Tests;

/// <summary>Attaching and detaching the Slack module.</summary>
[TestFixture, Parallelizable]
public sealed class SlackModuleTests {
    [Test, Parallelizable, Category("Unit")]
    [Description("A disabled module adds no service of its own to the container.")]
    public void ConfigureServices_SlackDisabled_RegistersNothing() {
        ServiceCollection services = new();

        new SlackModule().ConfigureServices(services, new ConfigurationBuilder().Build());

        Assert.That(services.Where(service => (service.ServiceType.FullName ?? "").Contains("Slack") ||
            service.ImplementationType?.Assembly == typeof(SlackModule).Assembly), Is.Empty);
    }

    [Test, Parallelizable]
    [Description("A host without the switch has neither the Slack table nor any Slack route.")]
    public async Task CreateSchemaAsync_SlackDisabled_LeavesNoTableAndNoRoute() {
        using DatabaseFixture database = new([new SlackModule()]);
        using SlackFixture fixture = await SlackFixture.CreateAsync(overrides: new Dictionary<string, string?> { ["Slack:Enabled"] = "false" });
        string key = await fixture.Database.AddApiKeyAsync(fixture.RecipientId, SlackFixture.Pepper, "read", "write");

        long tables = (long)(await database.EntityManager.DBClient.ScalarAsync(
            "SELECT COUNT(*) FROM sqlite_master WHERE name IN ('slackinbound', 'slackdelivery')"))!;
        HttpResponseMessage list = await fixture.GetAsync(Rest.PathQuery(
            new QueryParameters(new QueryParameter("messageId", "1")), TestSetup.BaseUrl, "api/slack/inbox-messages"), key);
        HttpResponseMessage activity = await fixture.GetAsync(Rest.Path(TestSetup.BaseUrl, "api/messages", 1L, "slack", "activity"), key);

        string?[] routes = fixture.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Select(endpoint => endpoint.RoutePattern.RawText).ToArray();

        Assert.That(tables, Is.Zero);
        Assert.That(routes, Has.Some.Contains("api/nodes"));
        Assert.That(routes, Has.None.Contains("slack"));
        Assert.That(new[] { list.StatusCode, activity.StatusCode }, Is.All.EqualTo(HttpStatusCode.NotFound));
    }

    [Test, Parallelizable]
    [Description("An enabled module creates its tables through the core schema step.")]
    public async Task CreateSchemaAsync_SlackEnabled_CreatesTheTable() {
        using DatabaseFixture database = new([new SlackModule()], new Dictionary<string, string?> { ["Slack:Enabled"] = "true" });

        long tables = (long)(await database.EntityManager.DBClient.ScalarAsync(
            "SELECT COUNT(*) FROM sqlite_master WHERE name IN ('slackinbound', 'slackdelivery')"))!;

        Assert.That(tables, Is.EqualTo(2));
    }

    [Test, Parallelizable, Category("Unit")]
    [Description("Starting is refused with the name of the setting which is missing or unusable.")]
    [TestCase("Auth:Enabled", "false")]
    [TestCase("Slack:SigningSecret", null)]
    [TestCase("Slack:SigningSecret", " ")]
    [TestCase("Slack:BotToken", "")]
    public void ConfigureServices_UnusableSetting_NamesIt(string key, string? value) {
        Dictionary<string, string?> settings = new() {
            ["Slack:Enabled"] = "true", ["Auth:Enabled"] = "true",
            ["Slack:SigningSecret"] = SlackFixture.Secret, ["Slack:BotToken"] = SlackFixture.BotToken
        };
        settings[key] = value;

        InvalidOperationException? refused = Assert.Throws<InvalidOperationException>(() => new SlackModule()
            .ConfigureServices(new ServiceCollection(), new ConfigurationBuilder().AddInMemoryCollection(settings).Build()));

        Assert.That(refused!.Message, Does.Contain(key));
    }

    [Test, Parallelizable]
    [Description("A leftover sender setting neither stops the start nor allows the named user to send.")]
    [TestCase("Slack:AllowedSenderIds:0", "1")]
    [TestCase("Slack:AllowedSenderIds:0", "0")]
    [TestCase("Slack:AllowedSenderIds:0", "nobody")]
    [TestCase("Slack:AllowedSenderIds", "1")]
    public async Task ConfigureServices_FormerSenderKeySet_IsIgnored(string setting, string value) {
        using SlackFixture fixture = await SlackFixture.CreateAsync(
            overrides: new Dictionary<string, string?> { [setting] = value }, allowSender: false);
        Assert.That(fixture.RecipientId, Is.EqualTo(1));
        string key = await fixture.Database.AddApiKeyAsync(fixture.RecipientId, SlackFixture.Pepper, "read");

        HttpResponseMessage response = await fixture.GetAsync(Rest.Path(TestSetup.BaseUrl, "api/slack/people"), key);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), await response.Content.ReadAsStringAsync());
        Assert.That(fixture.Slack.Calls, Is.Empty);
    }

    [Test, Parallelizable]
    [Description("A leftover list owner setting neither stops the start nor lets the list of the named user open a channel.")]
    [TestCase("3")]
    [TestCase("0")]
    [TestCase("nobody")]
    public async Task ConfigureServices_FormerListKeySet_IsIgnored(string value) {
        using SlackFixture fixture = await SlackFixture.CreateAsync(
            overrides: new Dictionary<string, string?> { ["Slack:PartnerListOwnerId"] = value });
        long named = await fixture.Database.AddUserAsync("read", "write");
        Assert.That(named, Is.EqualTo(3));
        await fixture.Database.AddNodeAsync("slack-partner-channels", "partners", named, NodeAccess.Read, SlackFixture.Channel);

        HttpResponseMessage response = await fixture.PostEventAsync(fixture.Message(SlackFixture.Partner), shared: true);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(fixture.Logs.Messages, Does.Contain("event=slack.dropped category=channel-closed"));
        Assert.That(await fixture.MessagesAsync(), Is.Empty);
    }

    [Test, Parallelizable, Category("Unit")]
    [Description("The module brings everything its background worker needs, also without another module.")]
    public void ConfigureServices_SlackOnly_BuildsTheRetentionWorker() {
        ServiceCollection services = new();
        services.AddLogging();
        new SlackModule().ConfigureServices(services, new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            ["Slack:Enabled"] = "true", ["Auth:Enabled"] = "true",
            ["Slack:SigningSecret"] = SlackFixture.Secret, ["Slack:BotToken"] = SlackFixture.BotToken
        }).Build());
        using ServiceProvider provider = services.BuildServiceProvider();

        using SlackRetentionWorker worker = ActivatorUtilities.CreateInstance<SlackRetentionWorker>(provider);

        Assert.That(worker, Is.Not.Null);
    }
}
