#nullable enable
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;
using Backend.Models.Auth;
using Backend.Services.Auth;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Pooshit.AspNetCore.Services.Errors;
using Pooshit.Http;
using Pooshit.Http.Paths;
using Pooshit.Json;

namespace Backend.tests.Tests;

/// <summary>Qualifies how every JSON body endpoint of the core answers a body it cannot use.</summary>
[TestFixture, Parallelizable]
public class RequestBodyHttpTests {
    static readonly string[] ObjectEndpoints = [
        "POST api/nodes", "POST api/nodes/1/links", "POST api/nodehooks", "DELETE api/nodehooks", "POST api/messages",
        "POST api/messages/1/replies", "POST api/organizations", "POST api/apikeys", "POST api/users",
        "POST api/apikeys/enrollments", "POST api/apikeys/enrollments/redemptions"
    ];

    static readonly string[] ArrayEndpoints = [
        "PATCH api/nodes/1", "PATCH api/nodes/1/content", "PATCH api/nodes/1/links/2", "PATCH api/organizations/1",
        "PATCH api/apikeys/1", "PATCH api/users/me", "PATCH api/users/1"
    ];

    static readonly string[] ReferenceBodyEndpoints = [
        "POST api/nodes", "POST api/nodehooks", "DELETE api/nodehooks", "POST api/messages", "POST api/messages/1/replies",
        "POST api/organizations", "POST api/apikeys", "POST api/users",
        "POST api/apikeys/enrollments", "POST api/apikeys/enrollments/redemptions", .. ArrayEndpoints
    ];

    static async Task AssertBadParameter(string endpoint, string body, string text) {
        await using WebApplicationFactory<Program> factory = TestSetup.CreateTestFactory(configuration: new Dictionary<string, string?> {
            ["Auth:Enabled"] = "true",
            ["DIVOID_KEY_PEPPER"] = "request-body-test-pepper-32-bytes-minimum",
            ["Keycloak:Audience"] = "divoid-tests"
        });
        using IServiceScope scope = factory.Services.CreateScope();
        ApiKeyDetails key = await scope.ServiceProvider.GetRequiredService<IApiKeyService>()
            .CreateUserWithKey("caller", "caller@example.invalid", ["admin", "write", "read"]);
        IHttpService http = TestSetup.HttpServiceFor(factory);
        string[] parts = endpoint.Split(' ');
        using HttpRequestMessage request = await http.CreateRequest(Rest.Path(TestSetup.BaseUrl, parts[1]), new HttpMethod(parts[0]), null);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key.PlaintextKey);
        request.Content = new ByteArrayContent(Encoding.UTF8.GetBytes(body));
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

        using HttpResponseMessage response = await http.Send<HttpResponseMessage>(request, null);

        string wire = await response.Content.ReadAsStringAsync();
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), wire);
        ErrorResponse error = Json.Read<ErrorResponse>(wire);
        Assert.Multiple(() => {
            Assert.That(error.Code, Is.EqualTo("badparameter"));
            Assert.That(error.Text, Is.EqualTo(text));
        });
    }

    [Test, Parallelizable]
    public Task ReadRequestBodyAsync_UnreadableObjectBody_AnswersBadParameter(
        [ValueSource(nameof(ObjectEndpoints))] string endpoint,
        [Values("{", "[]", "\"file\"")] string body) =>
        AssertBadParameter(endpoint, body, "The request body could not be read");

    [Test, Parallelizable]
    public Task ReadRequestBodyAsync_UnreadableArrayBody_AnswersBadParameter(
        [ValueSource(nameof(ArrayEndpoints))] string endpoint,
        [Values("{", "{}", "\"file\"")] string body) =>
        AssertBadParameter(endpoint, body, "The request body could not be read");

    [Test, Parallelizable]
    public Task ReadRequestBodyAsync_EmptyOrNullBody_AnswersBodyRequired(
        [ValueSource(nameof(ReferenceBodyEndpoints))] string endpoint,
        [Values("", "null")] string body) =>
        AssertBadParameter(endpoint, body, "A request body is required");

    [Test, Parallelizable]
    public Task ReadRequestBodyAsync_EmptyBodyForValueParameter_AnswersBodyRequired() =>
        AssertBadParameter("POST api/nodes/1/links", "", "A request body is required");

    static readonly string[] BoundObjectEndpoints = [
        "POST api/nodes", "POST api/nodehooks", "DELETE api/nodehooks", "POST api/messages", "POST api/messages/1/replies",
        "POST api/organizations", "POST api/apikeys", "POST api/users", "PUT api/onboarding"
    ];

    [Test, Parallelizable]
    public Task ReadRequestBodyAsync_UnknownFieldInObjectBody_AnswersBadParameterNamingIt(
        [ValueSource(nameof(BoundObjectEndpoints))] string endpoint) =>
        AssertBadParameter(endpoint, "{\"nope\":null}", "Unknown fields in the request body: nope.");

    [Test, Parallelizable]
    public Task ReadRequestBodyAsync_UnknownFieldInArrayBody_AnswersBadParameterNamingIt(
        [ValueSource(nameof(ArrayEndpoints))] string endpoint) =>
        AssertBadParameter(endpoint, "[{\"nope\":1}]", "Unknown fields in the request body: [0].nope.");

    [Test, Parallelizable]
    [Description("DiVoid #46306: an unknown field name shortened inside a surrogate pair leaves the pair out.")]
    public Task ReadRequestBodyAsync_UnknownFieldCutInsideSurrogatePair_NamesWholeCharacters() {
        string kept = new('f', 63);

        return AssertBadParameter("POST api/nodes", $"{{\"{kept}\U0001F600tail\":1}}", $"Unknown fields in the request body: {kept}....");
    }
}
