using System.Net;
using Backend.Modules;
using Backend.tests.Fixtures;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Pooshit.Http;
using Pooshit.Http.Paths;

namespace Backend.tests.Tests;

/// <summary>Attaching and detaching the alert receiver.</summary>
[TestFixture, Parallelizable]
public sealed class GoogleCloudAlertsModuleTests {
    static Task<object?> IncidentTables(DatabaseFixture database) =>
        database.EntityManager.DBClient.ScalarAsync("SELECT COUNT(*) FROM sqlite_master WHERE name = 'googlecloudincident'")!;

    [Test, Parallelizable]
    public async Task CreateSchemaAsync_NoSetting_CreatesTheTable() {
        using DatabaseFixture database = new([new GoogleCloudAlertsModule()]);

        Assert.That(await IncidentTables(database), Is.EqualTo(1L));
    }

    [TestCase(true, true), Parallelizable]
    [TestCase(false, false)]
    public async Task MapEndpoints_Authentication_DecidesWhetherTheAlertAddressExists(bool authEnabled, bool mapped) {
        Dictionary<string, string?> settings = AlertFixture.Configuration(TestRunDirectory.DatabasePath("alerts-route-" + Guid.NewGuid().ToString("N")));
        settings["Auth:Enabled"] = authEnabled ? "true" : "false";
        settings["GoogleCloudAlerts:RecipientId"] = "1";
        settings["GoogleCloudAlerts:Tag"] = AlertFixture.Tag;
        using IHost host = TestSetup.CreateTestHost([new GoogleCloudAlertsModule()], _ => { }, settings);
        await host.StartAsync();

        string?[] routes = host.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Select(endpoint => endpoint.RoutePattern.RawText).ToArray();

        Assert.That(routes, Has.Some.Contains("api/nodes"));
        Assert.That(routes.Any(route => route!.Contains("alerts")), Is.EqualTo(mapped));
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
