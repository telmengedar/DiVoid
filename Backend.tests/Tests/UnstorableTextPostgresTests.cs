using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Backend.Models.Nodes;
using Backend.Services.Embeddings;
using Backend.tests.Fixtures;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Pooshit.AspNetCore.Services.Errors;
using Pooshit.Http;
using Pooshit.Http.Paths;
using Pooshit.Json;

namespace Backend.tests.Tests;

/// <summary>What the API answers on PostgreSQL when a request carries text the database cannot store.</summary>
[TestFixture, Parallelizable]
public class UnstorableTextPostgresTests {
    const string Nul = "Text contains a NUL character (U+0000), which cannot be stored.";
    const string Surrogate = "Text contains an unpaired surrogate, which cannot be stored.";
    const string TooLong = "Text is too long to be stored.";

    static EmbeddingPostgresDatabase CreateDatabase() {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("POSTGRES_CONNECTION"))) Assert.Ignore("POSTGRES_CONNECTION is required");
        return new();
    }

    static WebApplicationFactory<Program> CreateFactory(EmbeddingPostgresDatabase database) {
        NpgsqlConnectionStringBuilder connection = new(database.ConnectionString);
        return TestSetup.CreateTestFactory(
            configuration: new Dictionary<string, string?> {
                ["Database:Type"] = "Postgres",
                ["Database:Host"] = connection.Host,
                ["Database:Port"] = connection.Port.ToString(),
                ["Database:Instance"] = connection.Database,
                ["Database:User"] = connection.Username,
                ["Database:Password"] = connection.Password
            },
            configureServices: services => services.AddSingleton<IEmbeddingCapability>(new EmbeddingCapability(true, new StubFunctionEmbeddingProducer())));
    }

    static async Task<HttpResponseMessage> Send(IHttpService http, HttpMethod method, string url, HttpContent? content = null) {
        using HttpRequestMessage request = await http.CreateRequest(url, method, null);
        request.Content = content;
        return await http.Send<HttpResponseMessage>(request, null);
    }

    static HttpContent Body(byte[] data, string contentType) {
        ByteArrayContent content = new(data);
        content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        return content;
    }

    static HttpContent JsonBody(string json) => Body(Encoding.UTF8.GetBytes(json), "application/json");

    static async Task<long> CreateNode(IHttpService http) {
        using HttpResponseMessage response = await Send(http, HttpMethod.Post, Rest.Path(TestSetup.BaseUrl, "api", "nodes"), JsonBody("{\"type\":\"task\",\"name\":\"seed\"}"));
        return Json.Read<NodeDetails>(await response.Content.ReadAsStringAsync()).Id!.Value;
    }

    static async Task AssertRefused(HttpResponseMessage response, string expected) {
        string body = await response.Content.ReadAsStringAsync();
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), body);
        ErrorResponse error = Json.Read<ErrorResponse>(body);
        Assert.That(error.Code, Is.EqualTo("badparameter"));
        Assert.That(error.Text, Is.EqualTo(expected));
    }

    [TestCase("POST", "api/nodes", "{\"type\":\"task\",\"name\":\"a\\u0000\"}", Nul), Parallelizable]
    [TestCase("POST", "api/nodes", "{\"type\":\"t\\u0000\",\"name\":\"a\"}", Nul)]
    [TestCase("POST", "api/nodes", "{\"type\":\"task\",\"name\":\"a\\ud800\"}", Surrogate)]
    [TestCase("POST", "api/users", "{\"name\":\"a\\u0000\",\"email\":\"a@x\"}", Nul)]
    [TestCase("POST", "api/organizations", "{\"name\":\"a\\u0000\"}", Nul)]
    public async Task InvokeAsync_UnstorableBodyText_AnswersBadRequest(string method, string route, string json, string expected) {
        using EmbeddingPostgresDatabase database = CreateDatabase();
        using WebApplicationFactory<Program> factory = CreateFactory(database);
        IHttpService http = TestSetup.HttpServiceFor(factory);

        using HttpResponseMessage response = await Send(http, new HttpMethod(method), Rest.Path(TestSetup.BaseUrl, route), JsonBody(json));

        await AssertRefused(response, expected);
    }

    [TestCase("name", "a\0"), Parallelizable]
    [TestCase("type", "a\0%")]
    [TestCase("status", "a\0")]
    [TestCase("path", "[name:a\0]")]
    public async Task InvokeAsync_NulInQueryParameter_AnswersBadRequest(string key, string value) {
        using EmbeddingPostgresDatabase database = CreateDatabase();
        using WebApplicationFactory<Program> factory = CreateFactory(database);
        IHttpService http = TestSetup.HttpServiceFor(factory);

        using HttpResponseMessage response = await http.Get<HttpResponseMessage>(Rest.PathQuery(new QueryParameters(key, value), TestSetup.BaseUrl, "api", "nodes"));

        await AssertRefused(response, Nul);
    }

    [TestCase("status", 100), Parallelizable]
    [TestCase("status", 400)]
    [TestCase("name", 400)]
    public async Task InvokeAsync_UnindexablyLongText_AnswersBadRequest(string field, int blocks) {
        using EmbeddingPostgresDatabase database = CreateDatabase();
        using WebApplicationFactory<Program> factory = CreateFactory(database);
        IHttpService http = TestSetup.HttpServiceFor(factory);
        string value = string.Concat(Enumerable.Range(0, blocks).Select(_ => Guid.NewGuid().ToString("N")));
        NodeDetails node = new() { Type = "task", Name = field == "name" ? value : "seed", Status = field == "status" ? value : null };

        using HttpResponseMessage response = await Send(http, HttpMethod.Post, Rest.Path(TestSetup.BaseUrl, "api", "nodes"), JsonBody(Json.WriteString(node)));

        await AssertRefused(response, TooLong);
    }

    [TestCase(null), Parallelizable]
    [TestCase("body")]
    [Description("DiVoid #45632: a node whose name is cut for embedding inside a surrogate pair is stored and embedded.")]
    public async Task InvokeAsync_EmbeddingCutInsideSurrogatePair_StoresAndEmbedsNode(string? content) {
        using EmbeddingPostgresDatabase database = CreateDatabase();
        using WebApplicationFactory<Program> factory = CreateFactory(database);
        IHttpService http = TestSetup.HttpServiceFor(factory);
        NodeDetails node = new() { Type = "task", Name = "a" + string.Concat(Enumerable.Repeat("\U0001F600", 4500)) };

        using HttpResponseMessage created = await Send(http, HttpMethod.Post, Rest.Path(TestSetup.BaseUrl, "api", "nodes"), JsonBody(Json.WriteString(node)));
        Assert.That(created.StatusCode, Is.EqualTo(HttpStatusCode.OK), await created.Content.ReadAsStringAsync());
        long id = Json.Read<NodeDetails>(await created.Content.ReadAsStringAsync()).Id!.Value;
        if (content != null) {
            using HttpResponseMessage uploaded = await Send(http, HttpMethod.Post, Rest.Path(TestSetup.BaseUrl, "api", "nodes", id, "content"), Body(Encoding.UTF8.GetBytes(content), "text/plain"));
            Assert.That(uploaded.StatusCode, Is.EqualTo(HttpStatusCode.OK), await uploaded.Content.ReadAsStringAsync());
        }

        Assert.That(database.Scalar<string>("SELECT name FROM node WHERE id = @id", ("id", id)), Is.EqualTo(node.Name));
        Assert.That(database.Scalar<bool>("SELECT embedding IS NOT NULL FROM node WHERE id = @id", ("id", id)), Is.True);
    }

    [TestCase("text/plain"), Parallelizable]
    [TestCase("application/json")]
    [Description("The refused upload leaves the node's earlier content in place.")]
    public async Task InvokeAsync_NulInTextContent_AnswersBadRequestAndKeepsContent(string contentType) {
        using EmbeddingPostgresDatabase database = CreateDatabase();
        using WebApplicationFactory<Program> factory = CreateFactory(database);
        IHttpService http = TestSetup.HttpServiceFor(factory);
        string url = Rest.Path(TestSetup.BaseUrl, "api", "nodes", await CreateNode(http), "content");
        using HttpResponseMessage stored = await Send(http, HttpMethod.Post, url, Body("before"u8.ToArray(), "text/plain"));
        Assert.That(stored.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        using HttpResponseMessage response = await Send(http, HttpMethod.Post, url, Body("a\0b"u8.ToArray(), contentType));

        await AssertRefused(response, Nul);
        using HttpResponseMessage read = await http.Get<HttpResponseMessage>(url);
        Assert.That(await read.Content.ReadAsByteArrayAsync(), Is.EqualTo("before"u8.ToArray()));
    }

    [TestCase("application/octet-stream", new byte[] { 0x61, 0x00, 0xff }), Parallelizable]
    [TestCase("text/plain", new byte[] { 0x61, 0xff })]
    [Description("Content the database can hold is stored byte for byte.")]
    public async Task InvokeAsync_StorableContent_ReadsBackUnchanged(string contentType, byte[] data) {
        using EmbeddingPostgresDatabase database = CreateDatabase();
        using WebApplicationFactory<Program> factory = CreateFactory(database);
        IHttpService http = TestSetup.HttpServiceFor(factory);
        string url = Rest.Path(TestSetup.BaseUrl, "api", "nodes", await CreateNode(http), "content");

        using HttpResponseMessage response = await Send(http, HttpMethod.Post, url, Body(data, contentType));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        using HttpResponseMessage read = await http.Get<HttpResponseMessage>(url);
        Assert.That(await read.Content.ReadAsByteArrayAsync(), Is.EqualTo(data));
    }
}
