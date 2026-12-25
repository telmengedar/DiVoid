#nullable enable
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using Backend.tests.Fixtures;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Pooshit.AspNetCore.Services.Errors;
using Pooshit.Http;
using Pooshit.Http.Paths;
using Pooshit.Json;

namespace Backend.tests.Tests;

/// <summary>Checks the answer to a failure no handler is made for and the log entry it names.</summary>
[TestFixture, Parallelizable]
public class UnhandledErrorHttpTests {
    const string Prefix = "An unexpected error occurred. Error id: ";

    [TestCase(false, "nodetype", "api/nodes"), TestCase(true, "nodetype", "api/nodes")]
    [TestCase(false, "nodehook", "api/nodehooks"), TestCase(true, "nodehook", "api/nodehooks")]
    [TestCase(false, "node", "api/v1/nodechanges"), TestCase(true, "node", "api/v1/nodechanges")]
    [Parallelizable]
    public async Task HandleError_DatabaseFailure_AnswersNeutralTextWithLoggedId(bool postgres, string table, string route) {
        LogCapture logs = new();
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync(postgres,
            configureServices: services => services.AddSingleton<ILoggerProvider>(logs));
        await fixture.Database.DBClient.NonQueryAsync($"ALTER TABLE {table} RENAME TO hidden_{table}");
        IHttpService http = fixture.HttpService();
        using HttpRequestMessage request = await http.CreateRequest(route.EndsWith("nodechanges")
            ? Rest.PathQuery(new QueryParameters("rootNodeId", fixture.RootId), TestSetup.BaseUrl, "api", "v1", "nodechanges")
            : Rest.Path(TestSetup.BaseUrl, route), HttpMethod.Get, null);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", fixture.Key.PlaintextKey);

        using HttpResponseMessage response = await http.Send<HttpResponseMessage>(request, null);

        string id = await AssertNeutral(response);
        (LogLevel level, Exception? exception, IReadOnlyDictionary<string, object?> fields) = Logged(logs, id);
        Assert.Multiple(() => {
            Assert.That(level, Is.EqualTo(LogLevel.Error));
            Assert.That(exception?.ToString(), Does.Contain(table).IgnoreCase);
        });
    }

    [Test, Parallelizable]
    public async Task HandleError_ModuleEndpointFails_AnswersNeutralTextWithLoggedId() {
        LogCapture logs = new();
        using IHost host = TestSetup.CreateTestHost([new FailingEndpointModule()],
            services => services.AddSingleton<ILoggerProvider>(logs), new Dictionary<string, string?> { ["Auth:Enabled"] = "false" });
        await host.StartAsync();
        IHttpService http = new HttpService(host.GetTestServer().CreateHandler());

        using HttpResponseMessage response = await http.Get<HttpResponseMessage>(Rest.Path(TestSetup.BaseUrl, "module", "failing"));

        string id = await AssertNeutral(response);
        Assert.That(Logged(logs, id).Exception?.Message, Is.EqualTo(FailingEndpointModule.Secret));
    }

    static async Task<string> AssertNeutral(HttpResponseMessage response) {
        string wire = await response.Content.ReadAsStringAsync();
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.InternalServerError), wire);
        Assert.That(response.Content.Headers.ContentType?.MediaType, Is.EqualTo("application/json"));
        ErrorResponse error = Json.Read<ErrorResponse>(wire);
        Assert.That(error.Code, Is.EqualTo(DefaultErrorCodes.Unhandled));
        Assert.That(error.Text, Does.StartWith(Prefix));
        string id = error.Text[Prefix.Length..];
        Assert.That(id, Is.Not.Empty);
        Assert.That(wire, Is.EqualTo(Json.WriteString(new ErrorResponse(DefaultErrorCodes.Unhandled, Prefix + id), JsonOptions.RestApi)));
        return id;
    }

    static (LogLevel Level, Exception? Exception, IReadOnlyDictionary<string, object?> Fields) Logged(LogCapture logs, string id)
        => logs.Entries.Single(entry => entry.Fields.TryGetValue("ErrorId", out object? value) && Equals(value, id));
}
