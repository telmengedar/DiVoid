using System.Net;
using Backend.Hosting;
using Backend.tests.Fixtures;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Pooshit.Http;
using Pooshit.Http.Paths;

namespace Backend.tests.Tests;

/// <summary>Checks the start routine composes modules into the authentication pipeline.</summary>
[TestFixture, Parallelizable]
public class ServiceHostTests {

    /// <summary>Checks a request with a malformed bearer reaches a self-authenticating endpoint without the default authentication step failing it.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task UseDiVoid_SelfAuthenticatingEndpoint_SkipsDefaultAuthentication() {
        LogCapture capture = new();
        using WebApplicationFactory<Program> factory = TestSetup.CreateTestFactory<Program>(
            configureServices: services => {
                services.RemoveAll<IHostedService>();
                services.AddSingleton<ILoggerProvider>(capture);
            },
            configuration: new Dictionary<string, string?> {
                ["Auth:Enabled"] = "true",
                ["Keycloak:Audience"] = "service-host-tests",
                ["DIVOID_KEY_PEPPER"] = "service-host-test-pepper-0000000000000000000"
            },
            modules: [new SelfAuthenticatingModule()]);
        IHttpService http = TestSetup.HttpServiceFor(factory);
        HttpOptions malformed = new() { TokenProvider = new NodeChangeTokenProvider("malformed-key") };

        using HttpResponseMessage control = await http.Get<HttpResponseMessage>(Rest.Path(TestSetup.BaseUrl, "module", "defaultauth"), malformed);
        Assert.That(capture.Messages.Count(message => message.Contains("event=auth.failed") && message.Contains(SelfAuthenticatingModule.DefaultAuthenticationPath)), Is.EqualTo(1),
            "the default authentication step must fail the malformed bearer on an endpoint without the marker");
        using HttpResponseMessage response = await http.Get<HttpResponseMessage>(Rest.Path(TestSetup.BaseUrl, "module", "selfauth"), malformed);

        Assert.That(control.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await response.Content.ReadAsStringAsync(), Is.EqualTo("ran"));
        Assert.That(capture.Messages.Count(message => message.Contains("event=auth.failed") && message.Contains(SelfAuthenticatingModule.SelfAuthenticatingPath)), Is.Zero,
            "the default authentication step must not run for the marked endpoint");
    }

    /// <summary>Checks the start routine hands its modules to the CLI verb.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, NonParallelizable]
    [Description("The start routine writes the process-wide exit code and the environment, so this test must not overlap other tests.")]
    public async Task RunAsync_CliVerb_HandsModulesToDispatcher() {
        RecordingModule module = new();

        CliResult result = await CliInProcess.RunAsync(async () => {
            await ServiceHost.RunAsync(["backfill-embeddings"], module);
            return Environment.ExitCode;
        });

        Assert.That(result.StdErr, Does.Contain("event=cli.backfill-embeddings exitCode=0"), "the verb must have run, otherwise the module count proves nothing");
        Assert.That(module.ServiceCalls, Is.EqualTo(1));
    }
}
