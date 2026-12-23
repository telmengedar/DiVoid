#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Tasks;
using Backend.Models.Auth;
using Backend.Services.Auth;
using Backend.Services.ReplyChannels;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Moq;
using Pooshit.AspNetCore.Services.Errors;
using Pooshit.Http;
using Pooshit.Http.Paths;
using Pooshit.Json;

namespace Backend.tests.Tests;

/// <summary>Qualifies how the service answers bodies above the limits of a real Kestrel server.</summary>
[TestFixture, Parallelizable]
public class RequestBodyLimitHttpTests {
    const long DefaultLimit = 30_000_000;

    static async Task AssertTooLarge(HttpMethod method, Func<string, string> url, string contentType, long length, long limit) {
        Mock<IMessageReplyChannel> channel = new();
        channel.Setup(c => c.ClaimsAsync(It.IsAny<long>(), It.IsAny<long>())).ReturnsAsync(true);
        using IHost host = TestSetup.CreateKestrelHost([], services => services.AddSingleton(channel.Object), new Dictionary<string, string?> {
            ["Auth:Enabled"] = "true",
            ["DIVOID_KEY_PEPPER"] = "body-limit-test-pepper-32-bytes-minimum",
            ["Keycloak:Audience"] = "divoid-tests",
            ["Database:Source"] = TestRunDirectory.DatabasePath($"divoid_body_limit_test_{Guid.NewGuid():N}")
        });
        await host.StartAsync();
        using IServiceScope scope = host.Services.CreateScope();
        ApiKeyDetails key = await scope.ServiceProvider.GetRequiredService<IApiKeyService>()
            .CreateUserWithKey("uploader", "uploader@example.invalid", ["write"]);
        string address = host.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        IHttpService http = new HttpService(new SocketsHttpHandler { Expect100ContinueTimeout = TimeSpan.FromSeconds(30) });
        using HttpRequestMessage request = await http.CreateRequest(url(address), method, null);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key.PlaintextKey);
        request.Headers.ExpectContinue = true;
        request.Content = new ByteArrayContent(new byte[length]);
        request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);

        using HttpResponseMessage response = await http.Send<HttpResponseMessage>(request, null);

        string wire = await response.Content.ReadAsStringAsync();
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.RequestEntityTooLarge), wire);
        ErrorResponse error = Json.Read<ErrorResponse>(wire);
        Assert.Multiple(() => {
            Assert.That(error.Code, Is.EqualTo("request_rejected"));
            Assert.That(error.Text, Does.Contain($"{limit} bytes"));
        });
    }

    [Test, Parallelizable]
    public Task UploadContent_BodyAboveDefaultLimit_AnswersRequestRejected() =>
        AssertTooLarge(HttpMethod.Post, address => Rest.Path(address, "api/nodes", 1, "content"), "text/plain", DefaultLimit + 1, DefaultLimit);

    [Test, Parallelizable]
    public Task ReadRequestBodyAsync_BodyAboveDefaultLimit_AnswersRequestRejected() =>
        AssertTooLarge(HttpMethod.Post, address => Rest.Path(address, "api/nodes"), "application/json", DefaultLimit + 1, DefaultLimit);

    [Test, Parallelizable]
    public Task Stage_BodyAboveRouteLimit_AnswersRequestRejected() =>
        AssertTooLarge(HttpMethod.Put, address => Rest.Path(address, "api/messages", 1, "replies", Guid.NewGuid(), "file"), "multipart/form-data; boundary=cut",
            FileStageEnvelope.MaxRequestBytes + 1, FileStageEnvelope.MaxRequestBytes);
}
