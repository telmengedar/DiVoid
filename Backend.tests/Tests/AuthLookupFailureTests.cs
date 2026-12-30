#nullable enable
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using Backend.Models.Auth;
using Backend.Services.Auth;
using Backend.tests.Fixtures;
using Microsoft.Extensions.DependencyInjection;
using Pooshit.AspNetCore.Services.Errors;
using Pooshit.Http;
using Pooshit.Http.Paths;
using Pooshit.Json;

namespace Backend.tests.Tests;

/// <summary>Checks the answer to a credential which the database could not verify.</summary>
[TestFixture, Parallelizable]
public class AuthLookupFailureTests {
    [TestCase("apikey"), TestCase("divoid_user"), Parallelizable]
    public async Task HandleAuthenticateAsync_KeyLookupFails_ReturnsServiceUnavailable(string table) {
        using JwtAuthFixture fixture = new();
        ApiKeyDetails key = await fixture.Services.GetRequiredService<IApiKeyService>().CreateUserWithKey("lookup-caller", "lookup@test.invalid", ["read"]);
        await fixture.EntityManager.DBClient.NonQueryAsync($"DROP TABLE {table}");
        IHttpService http = fixture.HttpService();
        using HttpRequestMessage request = await http.CreateRequest(Rest.Path(TestSetup.BaseUrl, "api/nodes"), HttpMethod.Get, null);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key.PlaintextKey);

        using HttpResponseMessage response = await http.Send<HttpResponseMessage>(request, null);

        string wire = await response.Content.ReadAsStringAsync();
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable), wire);
        ErrorResponse error = Json.Read<ErrorResponse>(wire);
        Assert.Multiple(() => {
            Assert.That(error.Code, Is.EqualTo("authorization_unavailable"));
            Assert.That(error.Text, Is.EqualTo("The API key could not be checked, try again later"));
            Assert.That(response.Headers.WwwAuthenticate, Is.Empty);
        });
    }

    [TestCase("api/users/me"), TestCase("api/health"), Parallelizable]
    public async Task TransformAsync_UserLookupFails_ReturnsServiceUnavailable(string path) {
        using JwtAuthFixture fixture = new();
        ApiKeyDetails key = await fixture.Services.GetRequiredService<IApiKeyService>().CreateUserWithKey("lookup-browser", "browser@test.invalid", ["read"]);
        string token = fixture.MintToken(userId: key.UserId);
        await fixture.EntityManager.DBClient.NonQueryAsync("DROP TABLE divoid_user");
        IHttpService http = fixture.HttpService();
        using HttpRequestMessage request = await http.CreateRequest(Rest.Path(TestSetup.BaseUrl, path), HttpMethod.Get, null);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using HttpResponseMessage response = await http.Send<HttpResponseMessage>(request, null);

        string wire = await response.Content.ReadAsStringAsync();
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable), wire);
        ErrorResponse error = Json.Read<ErrorResponse>(wire);
        Assert.Multiple(() => {
            Assert.That(error.Code, Is.EqualTo("authorization_unavailable"));
            Assert.That(error.Text, Is.EqualTo("The user could not be checked, try again later"));
            Assert.That(response.Headers.WwwAuthenticate, Is.Empty);
        });
    }
}
