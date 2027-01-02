using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Backend.Init;
using Backend.Models.Auth;
using Backend.Modules;
using Backend.Services.Auth;
using Backend.tests.Fixtures;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Pooshit.Http;
using Pooshit.Http.Paths;

namespace Backend.tests.Tests;

/// <summary>Checks which routes of the composed host a key with the message permission reaches.</summary>
[TestFixture, Parallelizable]
public sealed class MessageKeyRouteTests {
    const string Refusal = "only sends, lists, reads and deletes messages";

    static readonly string[] MessageRoutes = [
        "GET api/messages",
        "GET api/messages/{id:long}",
        "POST api/messages",
        "DELETE api/messages/{id:long}"
    ];

    static readonly string[] AnonymousRoutes = [
        "GET api/health",
        "GET api/onboarding",
        "POST api/apikeys/enrollments/redemptions",
        "POST api/slack/events",
        "POST api/slack/interactions"
    ];

    static Dictionary<string, string?> Configuration() {
        Dictionary<string, string?> configuration = new() {
            ["Auth:Enabled"] = "true",
            ["Keycloak:Audience"] = "divoid-tests",
            ["DIVOID_KEY_PEPPER"] = "message-key-test-pepper-000000000000000000",
            ["Teams:Enabled"] = "true",
            ["AzureAd:ClientId"] = TeamsWebhookFixture.ClientId,
            ["AzureAd:ClientCredentials:0:SourceType"] = "ClientSecret",
            ["AzureAd:ClientCredentials:0:ClientSecret"] = "synthetic-fixture-secret",
            ["Teams:Approval:Enabled"] = "true",
            ["Teams:Approval:TenantId"] = TeamsWebhookFixture.TenantId,
            ["Slack:Enabled"] = "true",
            ["Slack:SigningSecret"] = "synthetic-signing-secret",
            ["Slack:BotToken"] = "xoxb-synthetic"
        };
        foreach (string field in (string[])["RealmId", "IssuerBindingId", "IssuerBindingRevision", "ApproverBindingId", "ApproverBindingRevision", "BotId", "FromId", "AadObjectId", "ConversationId"])
            configuration["Teams:Approval:" + field] = "fixture";
        int principal = 0;
        foreach (string field in (string[])["RegistrarUserId", "RegistrarApiKeyId", "VerifierUserId", "VerifierApiKeyId", "HandlerUserId", "HandlerApiKeyId"])
            configuration["Teams:Approval:" + field] = (++principal).ToString();
        return configuration;
    }

    static string Template(RouteEndpoint endpoint) => endpoint.RoutePattern.RawText!.TrimStart('/');

    static string Sample(RoutePatternParameterPart parameter) {
        string[] constraints = parameter.ParameterPolicies.Select(policy => policy.Content!).ToArray();
        if (constraints.Contains("guid"))
            return "7d1c1f0e-1111-4222-8333-944444444444";
        return constraints.Contains("length(12)") ? "ABCDEFGHIJKL" : "1";
    }

    static string SamplePath(RouteEndpoint endpoint) => string.Join("/", endpoint.RoutePattern.PathSegments.Select(segment =>
        string.Concat(segment.Parts.Select(part => part switch {
            RoutePatternLiteralPart literal => literal.Content,
            RoutePatternParameterPart parameter => Sample(parameter),
            _ => ((RoutePatternSeparatorPart)part).Content
        }))));

    static async Task<(HttpStatusCode Status, string Body)> Send(IHttpService http, string method, string path, AuthenticationHeaderValue? credentials) {
        using HttpRequestMessage request = await http.CreateRequest(Rest.Path(TestSetup.BaseUrl, path), new HttpMethod(method), null);
        request.Headers.Authorization = credentials;
        using HttpResponseMessage response = await http.Send<HttpResponseMessage>(request, null);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    [Test, Parallelizable]
    [Description("Only the listed routes of the composed host answer a message key with anything but a refusal, and anonymous ones answer its bearer as they answer no credential.")]
    public async Task HandleAuthenticateAsync_MessageKeyOnEveryRoute_RefusedOutsideTheListedRoutes() {
        MatchedEndpointFilter matched = new();
        using WebApplicationFactory<Backend.Host.Program> factory = TestSetup.CreateTestFactory<Backend.Host.Program>(configuration: Configuration(),
            configureServices: services => {
                services.RemoveAll<IHostedService>();
                services.AddSingleton<IStartupFilter>(matched);
                services.AddMvcCore().AddApplicationPart(typeof(ScriptRequestsModule).Assembly);
            });
        await ActivatorUtilities.CreateInstance<DatabaseModelService>(factory.Services).StartAsync(CancellationToken.None);
        ApiKeyDetails key = await factory.Services.GetRequiredService<IApiKeyService>().CreateUserWithKey("message-only", "message@example.org", ["message"]);
        IHttpService http = TestSetup.HttpServiceFor(factory);
        AuthenticationHeaderValue[] credentials = [
            new("Bearer", key.PlaintextKey),
            new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("name:" + key.PlaintextKey)))
        ];

        RouteEndpoint[] endpoints = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.Cast<RouteEndpoint>().ToArray();
        List<string> open = [];
        List<string> anonymous = [];
        List<string> changedByBearer = [];
        foreach (RouteEndpoint endpoint in endpoints) {
            foreach (string method in endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["GET", "POST"]) {
                string route = $"{method} {Template(endpoint)}";
                List<(HttpStatusCode Status, string Body)> answers = [];
                foreach (AuthenticationHeaderValue credential in credentials) {
                    answers.Add(await Send(http, method, SamplePath(endpoint), credential));
                    Assert.That(matched.Last?.DisplayName, Is.EqualTo(endpoint.DisplayName), $"the sample request of {route} must reach that route");
                }

                bool refused = answers.All(answer => answer.Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                               && answers.Any(answer => answer.Status == HttpStatusCode.Forbidden && answer.Body.Contains(Refusal));
                if (!refused)
                    open.Add(route);

                if (endpoint.Metadata.GetMetadata<IAllowAnonymous>() != null) {
                    anonymous.Add(route);
                    if ((await Send(http, method, SamplePath(endpoint), null)).Status != answers[0].Status)
                        changedByBearer.Add(route);
                }
            }
        }

        string[] ofEveryModule = [
            "api/nodes", "api/teams/targets", "api/teams/messages", "i1/teams/approval-requests", "api/slack/messages",
            "api/script-requests", "api/alerts/google-cloud", "api/v1/messagechanges"
        ];
        Assert.That(endpoints.Select(Template), Is.SupersetOf(ofEveryModule));
        Assert.That(open, Is.EquivalentTo(MessageRoutes.Concat(AnonymousRoutes)));
        Assert.That(anonymous, Is.EquivalentTo(AnonymousRoutes));
        Assert.That(changedByBearer, Is.Empty);
    }
}
