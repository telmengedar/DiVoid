using System.Net;
using Backend.Modules;
using Backend.Services.GoogleCloudAlerts;
using Backend.tests.Fixtures;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Pooshit.Http;
using Pooshit.Http.Paths;

namespace Backend.tests.Tests;

/// <summary>Attaching and detaching the alert receiver.</summary>
[TestFixture, Parallelizable]
public sealed class GoogleCloudAlertsModuleTests {
    static IConfiguration Settings(Dictionary<string, string?> settings) => new ConfigurationBuilder().AddInMemoryCollection(settings).Build();

    static Task<object?> IncidentTables(DatabaseFixture database) =>
        database.EntityManager.DBClient.ScalarAsync("SELECT COUNT(*) FROM sqlite_master WHERE name = 'googlecloudincident'")!;

    [Test, Parallelizable, Category("Unit")]
    public void ConfigureServices_NoSetting_RegistersNothing() {
        ServiceCollection services = new();

        new GoogleCloudAlertsModule().ConfigureServices(services, Settings(new() { ["Auth:Enabled"] = "false" }));

        Assert.That(services, Is.Empty);
    }

    [TestCase("GoogleCloudAlerts:RecipientId", null), Parallelizable, Category("Unit")]
    [TestCase("GoogleCloudAlerts:RecipientId", "0")]
    [TestCase("GoogleCloudAlerts:RecipientId", "-2")]
    [TestCase("GoogleCloudAlerts:RecipientId", "selene")]
    [TestCase("GoogleCloudAlerts:Tag", null)]
    [TestCase("GoogleCloudAlerts:Tag", " ")]
    [TestCase("GoogleCloudAlerts:Tag", "two words")]
    [TestCase("GoogleCloudAlerts:Tag", "[teams]")]
    [TestCase("GoogleCloudAlerts:Tag", "a,b")]
    [TestCase("Auth:Enabled", "false")]
    public void ConfigureServices_UnusableSetting_NamesIt(string key, string? value) {
        Dictionary<string, string?> settings = AlertFixture.Configuration(":memory:");
        settings[key] = value;

        InvalidOperationException? refused = Assert.Throws<InvalidOperationException>(() =>
            new GoogleCloudAlertsModule().ConfigureServices(new ServiceCollection(), Settings(settings)));

        Assert.That(refused!.Message, Does.Contain(key));
    }

    [TestCase(128, true), Parallelizable, Category("Unit")]
    [TestCase(129, false)]
    public void ConfigureServices_TagAtTheLimit_AcceptsUpToIt(int length, bool accepted) {
        Dictionary<string, string?> settings = AlertFixture.Configuration(":memory:");
        settings["GoogleCloudAlerts:Tag"] = new string('t', length);

        bool started;
        try {
            new GoogleCloudAlertsModule().ConfigureServices(new ServiceCollection(), Settings(settings));
            started = true;
        } catch (InvalidOperationException) {
            started = false;
        }

        Assert.That(started, Is.EqualTo(accepted));
    }

    [Test, Parallelizable]
    public async Task CreateSchemaAsync_Configured_CreatesTheTable() {
        using DatabaseFixture database = new([new GoogleCloudAlertsModule()], AlertFixture.Configuration(":memory:"));

        Assert.That(await IncidentTables(database), Is.EqualTo(1L));
    }

    [Test, Parallelizable]
    public async Task MapEndpoints_NoSetting_HasNeitherRouteNorTable() {
        using DatabaseFixture database = new([new GoogleCloudAlertsModule()]);
        Dictionary<string, string?> settings = AlertFixture.Configuration(TestRunDirectory.DatabasePath("alerts-off-" + Guid.NewGuid().ToString("N")));
        settings.Remove("GoogleCloudAlerts:RecipientId");
        settings.Remove("GoogleCloudAlerts:Tag");
        using IHost host = TestSetup.CreateTestHost([new GoogleCloudAlertsModule()], _ => { }, settings);
        await host.StartAsync();

        string?[] routes = host.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Select(endpoint => endpoint.RoutePattern.RawText).ToArray();

        Assert.That(routes, Has.Some.Contains("api/nodes"));
        Assert.That(routes, Has.None.Contains("alerts"));
        Assert.That(await IncidentTables(database), Is.EqualTo(0L));
    }

    [Test, Parallelizable]
    [Description("The distribution which is deployed composes the receiver.")]
    public async Task Main_ConfiguredDistribution_AnswersOnTheAlertAddress() {
        using WebApplicationFactory<Backend.Host.Program> factory = TestSetup.CreateTestFactory<Backend.Host.Program>(
            databasePath: TestRunDirectory.DatabasePath("alerts-host-" + Guid.NewGuid().ToString("N")),
            configuration: AlertFixture.Configuration(TestRunDirectory.DatabasePath("alerts-host-" + Guid.NewGuid().ToString("N"))),
            configureServices: services => services.RemoveAll<IHostedService>());
        IHttpService http = new HttpService(factory.Server.CreateHandler());
        using HttpRequestMessage request = new(HttpMethod.Post, Rest.Path(TestSetup.BaseUrl, AlertFixture.Path));

        using HttpResponseMessage response = await http.Send<HttpResponseMessage>(request, null);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(response.Headers.WwwAuthenticate.Single().Scheme, Is.EqualTo("Basic"));
    }
}
