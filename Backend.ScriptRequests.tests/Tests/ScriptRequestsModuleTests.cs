using Backend.Modules;
using Backend.Services.Settings;
using Backend.tests.Fixtures;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Backend.tests.Tests;

/// <summary>When the feature is on, and when it has no endpoints.</summary>
[TestFixture, Parallelizable]
public sealed class ScriptRequestsModuleTests {
    static string?[] Routes(IServiceProvider services) => services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
        .Select(endpoint => endpoint.RoutePattern.RawText).ToArray();

    [TestCase("Auth:Enabled", "false", "authentication_disabled"), Parallelizable, Category("Unit")]
    [TestCase("Keycloak:Authority", "", "no_browser_login")]
    [TestCase("Scripts:Releasers:0", null, "release_list_empty")]
    public async Task MapEndpoints_FeatureOff_HasNoEndpointsAndSaysWhy(string key, string? value, string reason) {
        Dictionary<string, string?> settings = ScriptRequestFixture.Configuration();
        settings[key] = value;
        LogCapture logs = new();
        using IHost host = TestSetup.CreateTestHost([new ScriptRequestsModule(new FakeScriptRunner(), ScriptRequestFixture.Unreachable)], services => services.AddSingleton<ILoggerProvider>(logs), settings);

        await host.StartAsync();

        Assert.That(Routes(host.Services), Has.Some.Contains("api/nodes"));
        Assert.That(Routes(host.Services).Where(route => route!.Contains("script-requests")), Is.Empty);
        Assert.That(host.Services.GetServices<Setting>().Select(setting => setting.Name), Does.Not.Contain(ScriptRequestFixture.RepositoriesSetting));
        Assert.That(logs.Entries.Where(entry => entry.Fields.TryGetValue("Reason", out object? logged) && Equals(logged, reason)), Is.Not.Empty);
    }

    [TestCase(false, false, "no_script_user"), Parallelizable, Category("Unit")]
    [TestCase(true, true, "mounted_secret_readable")]
    public async Task MapEndpoints_ScriptUserNotFit_HasNoEndpointsAndSaysWhy(bool switches, bool readsSecrets, string reason) {
        LogCapture logs = new();
        FakeScriptRunner runner = new() { Switches = switches, ReadsSecrets = readsSecrets };
        using IHost host = TestSetup.CreateTestHost([new ScriptRequestsModule(runner, ScriptRequestFixture.Unreachable)],
            services => services.AddSingleton<ILoggerProvider>(logs), ScriptRequestFixture.Configuration());

        await host.StartAsync();

        Assert.That(Routes(host.Services), Has.Some.Contains("api/nodes"));
        Assert.That(Routes(host.Services).Where(route => route!.Contains("script-requests")), Is.Empty);
        Assert.That(logs.Entries.Where(entry => entry.Fields.TryGetValue("Reason", out object? logged) && Equals(logged, reason)),
            Is.Not.Empty);
    }

    [Test, Parallelizable, Category("Unit")]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public async Task CreateSchemaAsync_FeatureOn_ClosesOwnFilesForOtherUsers() {
        if (OperatingSystem.IsWindows())
            Assert.Ignore("File modes exist only outside Windows.");
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync();
        string file = fixture.Services.GetRequiredService<IConfiguration>()["Database:Source"]!;
        Assert.That(File.Exists(file), Is.True);

        UnixFileMode other = UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

        Assert.That(File.GetUnixFileMode(file) & other, Is.EqualTo(UnixFileMode.None));
        Assert.That(File.GetUnixFileMode(AppContext.BaseDirectory) & other, Is.EqualTo(UnixFileMode.None));
    }

    [TestCase(true), Parallelizable, Category("Unit")]
    [TestCase(false)]
    [Description("The deployed distribution composes the module; endpoints need a release list and a process which can switch users.")]
    public void MapEndpoints_ConfiguredDistribution_FollowsTheReleaseList(bool listed) {
        Dictionary<string, string?> settings = ScriptRequestFixture.Configuration();
        if (!listed)
            settings.Remove("Scripts:Releasers:0");
        using WebApplicationFactory<Backend.Host.Program> factory = TestSetup.CreateTestFactory<Backend.Host.Program>(
            databasePath: settings["Database:Source"], configuration: settings,
            configureServices: services => services.RemoveAll<IHostedService>());

        string?[] routes = Routes(factory.Services);

        Assert.That(routes, Has.Some.Contains("api/nodes"));
        Assert.That(routes.Any(route => route!.Contains("script-requests")), Is.EqualTo(listed && Environment.IsPrivilegedProcess));
    }
}
