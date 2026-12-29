#nullable enable
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;
using Backend.Models.Auth;
using Backend.Models.Nodes;
using Backend.Services.Auth;
using Backend.tests.Fixtures;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Pooshit.AspNetCore.Services.Errors;
using Pooshit.Http;
using Pooshit.Http.Paths;
using Pooshit.Json;

namespace Backend.tests.Tests;

/// <summary>Checks which fields of a JSON body are refused and which stay accepted.</summary>
[TestFixture, Parallelizable]
public class UnknownFieldHttpTests {
    const string JsonMediaType = "application/json";

    static async Task<(WebApplicationFactory<Program> Factory, ApiKeyDetails Key)> Start(LogCapture? logs = null) {
        WebApplicationFactory<Program> factory = TestSetup.CreateTestFactory(
            configureServices: services => {
                if (logs != null)
                    services.AddSingleton<ILoggerProvider>(logs);
            },
            configuration: new Dictionary<string, string?> {
                ["Auth:Enabled"] = "true",
                ["DIVOID_KEY_PEPPER"] = "unknown-field-test-pepper-32-bytes-minimum",
                ["Keycloak:Audience"] = "divoid-tests"
            });
        using IServiceScope scope = factory.Services.CreateScope();
        ApiKeyDetails key = await scope.ServiceProvider.GetRequiredService<IApiKeyService>()
            .CreateUserWithKey("caller", "caller@example.invalid", ["admin", "write", "read"]);
        return (factory, key);
    }

    static async Task<(HttpStatusCode Status, string Body)> Send(WebApplicationFactory<Program> factory, ApiKeyDetails key,
        HttpMethod method, string url, string? body = null, string mediaType = JsonMediaType) {
        IHttpService http = TestSetup.HttpServiceFor(factory);
        using HttpRequestMessage request = await http.CreateRequest(url, method, null);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key.PlaintextKey);
        if (body != null) {
            request.Content = new ByteArrayContent(Encoding.UTF8.GetBytes(body));
            request.Content.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
        }

        using HttpResponseMessage response = await http.Send<HttpResponseMessage>(request, null);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    static async Task<string> Accepted(WebApplicationFactory<Program> factory, ApiKeyDetails key, HttpMethod method, string url, string? body = null, string mediaType = JsonMediaType) {
        (HttpStatusCode status, string wire) = await Send(factory, key, method, url, body, mediaType);
        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), $"{method} {url} {body}: {wire}");
        return wire;
    }

    static async Task<string> Refused(WebApplicationFactory<Program> factory, ApiKeyDetails key, HttpMethod method, string url, string body) {
        (HttpStatusCode status, string wire) = await Send(factory, key, method, url, body);
        Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), wire);
        ErrorResponse error = Json.Read<ErrorResponse>(wire);
        Assert.That(error.Code, Is.EqualTo("badparameter"));
        return error.Text;
    }

    static string Nodes() => Rest.Path(TestSetup.BaseUrl, "api", "nodes");

    static string Node(long id) => Rest.Path(TestSetup.BaseUrl, "api", "nodes", id.ToString());

    static async Task<long> CreateNode(WebApplicationFactory<Program> factory, ApiKeyDetails key, string body = "{\"type\":\"task\",\"name\":\"subject\"}") =>
        Json.Read<NodeDetails>(await Accepted(factory, key, HttpMethod.Post, Nodes(), body)).Id!.Value;

    static async Task<long> CountNamed(WebApplicationFactory<Program> factory, ApiKeyDetails key, string name) {
        string wire = await Accepted(factory, key, HttpMethod.Get, Rest.PathQuery(new QueryParameters("name", name), TestSetup.BaseUrl, "api", "nodes"));
        return Json.Read<Dictionary<string, object>>(wire)["result"] is object[] rows ? rows.Length : -1;
    }

    [Test, Parallelizable]
    [TestCase("\"content\":\"text\"", "Content is not stored by create; write it afterwards with POST /api/nodes/{id}/content.")]
    [TestCase("\"content\":\"\"", "Content is not stored by create; write it afterwards with POST /api/nodes/{id}/content.")]
    [TestCase("\"root_node_id\":1", "Unknown fields in the request body: root_node_id. Use 'rootNodeId' instead of 'root_node_id'.")]
    [TestCase("\"skip-embedding\":true", "Unknown fields in the request body: skip-embedding. Use 'skipEmbedding' instead of 'skip-embedding'.")]
    [TestCase("\"extra_links\":[1]", "Unknown fields in the request body: extra_links. Use 'links' with a list of node ids, or POST /api/nodes/{id}/links.")]
    [TestCase("\"linkedto\":[1],\"extra_links\":[1]", "Unknown fields in the request body: linkedto, extra_links. Use 'links' with a list of node ids, or POST /api/nodes/{id}/links.")]
    [TestCase("\"Project_Id\":1", "Unknown fields in the request body: Project_Id. Use 'rootNodeId' for the project and 'links' for its group.")]
    [TestCase("\"rawContent\":\"AA==\"", "Unknown fields in the request body: rawContent.")]
    public async Task CreateNode_FieldItCannotStore_RefusesAndCreatesNothing(string field, string text) {
        (WebApplicationFactory<Program> factory, ApiKeyDetails key) = await Start();
        await using WebApplicationFactory<Program> server = factory;

        string actual = await Refused(server, key, HttpMethod.Post, Nodes(), "{\"type\":\"task\",\"name\":\"refused\"," + field + "}");

        Assert.That(actual, Is.EqualTo(text));
        Assert.That(await CountNamed(server, key, "refused"), Is.Zero);
    }

    [Test, Parallelizable]
    public async Task ReadRequestBodyAsync_MisspelledPatchValue_RefusesAndKeepsName() {
        (WebApplicationFactory<Program> factory, ApiKeyDetails key) = await Start();
        await using WebApplicationFactory<Program> server = factory;
        long id = await CreateNode(server, key);

        string text = await Refused(server, key, HttpMethod.Patch, Node(id), "[{\"op\":\"replace\",\"path\":\"/name\",\"valeu\":\"zz\"}]");

        Assert.That(text, Is.EqualTo("Unknown fields in the request body: [0].valeu."));
        Assert.That(Json.Read<NodeDetails>(await Accepted(server, key, HttpMethod.Get, Node(id))).Name, Is.EqualTo("subject"));
    }

    [Test, Parallelizable]
    public async Task ReadRequestBodyAsync_MoreThanTenUnknownFields_NamesTenAndCountsTheRest() {
        (WebApplicationFactory<Program> factory, ApiKeyDetails key) = await Start();
        await using WebApplicationFactory<Program> server = factory;
        string body = "{" + string.Join(",", Enumerable.Range(0, 12).Select(i => $"\"f{i}\":1")) + "}";

        string text = await Refused(server, key, HttpMethod.Post, Nodes(), body);

        Assert.That(text, Is.EqualTo("Unknown fields in the request body: f0, f1, f2, f3, f4, f5, f6, f7, f8, f9 and 2 more."));
    }

    [Test, Parallelizable]
    public async Task ReadRequestBodyAsync_OverlongName_IsCutOffInTheAnswer() {
        (WebApplicationFactory<Program> factory, ApiKeyDetails key) = await Start();
        await using WebApplicationFactory<Program> server = factory;

        string text = await Refused(server, key, HttpMethod.Post, Nodes(), "{\"" + new string('a', 200_000) + "\":1}");

        Assert.That(text, Is.EqualTo($"Unknown fields in the request body: {new string('a', 64)}...."));
    }

    [Test, Parallelizable]
    [TestCase("recipientUserId")]
    [TestCase("recipient_user_id")]
    public async Task ReadRequestBodyAsync_RecipientUserIdInMessage_HintsRecipientId(string name) {
        (WebApplicationFactory<Program> factory, ApiKeyDetails key) = await Start();
        await using WebApplicationFactory<Program> server = factory;

        string text = await Refused(server, key, HttpMethod.Post, Rest.Path(TestSetup.BaseUrl, "api", "messages"), "{\"" + name + "\":1}");

        Assert.That(text, Is.EqualTo($"Unknown fields in the request body: {name}. Use 'recipientId'."));
    }

    [Test, Parallelizable]
    public async Task ReadRequestBodyAsync_UnknownFieldInNestedObjects_NamesItsPath() {
        (WebApplicationFactory<Program> factory, ApiKeyDetails key) = await Start();
        await using WebApplicationFactory<Program> server = factory;

        string text = await Refused(server, key, HttpMethod.Post, Rest.Path(TestSetup.BaseUrl, "api", "messages", "1", "replies"),
            "{\"replyId\":\"r\",\"mentions\":[null,{\"id\":\"a\",\"extra\":1}],\"file\":{\"path\":\"x\"}}");

        Assert.That(text, Is.EqualTo("Unknown fields in the request body: mentions[1].extra, file.path."));
    }

    [Test, Parallelizable]
    public async Task ReadRequestBodyAsync_UnknownKeysInFreeFormValues_AreNotRefused() {
        (WebApplicationFactory<Program> factory, ApiKeyDetails key) = await Start();
        await using WebApplicationFactory<Program> server = factory;
        long id = await CreateNode(server, key);

        (HttpStatusCode patchStatus, string patched) = await Send(server, key, HttpMethod.Patch, Node(id), "[{\"op\":\"replace\",\"path\":\"/nope\",\"value\":{\"anything\":1}}]");
        (HttpStatusCode replyStatus, string replied) = await Send(server, key, HttpMethod.Post, Rest.Path(TestSetup.BaseUrl, "api", "messages", "1", "replies"),
            "{\"replyId\":\"7c1a9e02-3b4d-4f6a-8e21-5d90ab4c7e13\",\"card\":{\"anything\":{\"deeper\":1}}}");

        Assert.Multiple(() => {
            Assert.That(patchStatus, Is.EqualTo(HttpStatusCode.BadRequest), patched);
            Assert.That(replyStatus, Is.EqualTo(HttpStatusCode.NotFound), replied);
            Assert.That(patched, Does.Not.Contain("Unknown fields"));
            Assert.That(replied, Does.Not.Contain("Unknown fields"));
        });
    }

    [Test, Parallelizable]
    public async Task CreateNode_LinksOtherCaseAndNullContent_AreAccepted() {
        (WebApplicationFactory<Program> factory, ApiKeyDetails key) = await Start();
        await using WebApplicationFactory<Program> server = factory;
        long target = await CreateNode(server, key);

        long id = await CreateNode(server, key, "{\"TYPE\":\"task\",\"Name\":\"linked\",\"content\":null,\"links\":[" + target + "]}");

        string wire = await Accepted(server, key, HttpMethod.Get,
            Rest.PathQuery(new QueryParameters("ids", id), TestSetup.BaseUrl, "api", "nodes", "links"));
        Dictionary<string, object> link = (Dictionary<string, object>)((object[])Json.Read<Dictionary<string, object>>(wire)["result"]).Single();
        Assert.That(new[] { link["sourceId"], link["targetId"] }, Is.EquivalentTo(new object[] { target, id }));
    }

    [Test, Parallelizable]
    public async Task ReadRequestBodyAsync_ObjectsReadFromTheApiPostedBack_AreAccepted() {
        (WebApplicationFactory<Program> factory, ApiKeyDetails key) = await Start();
        await using WebApplicationFactory<Program> server = factory;
        long id = await CreateNode(server, key);
        string organizations = Rest.Path(TestSetup.BaseUrl, "api", "organizations");
        string hooks = Rest.Path(TestSetup.BaseUrl, "api", "nodehooks");
        string messages = Rest.Path(TestSetup.BaseUrl, "api", "messages");

        await Accepted(server, key, HttpMethod.Post, Nodes(), await Accepted(server, key, HttpMethod.Get, Node(id)));
        string organization = await Accepted(server, key, HttpMethod.Post, organizations, "{\"name\":\"first\"}");
        await Accepted(server, key, HttpMethod.Post, organizations, organization.Replace("first", "second"));
        string hook = await Accepted(server, key, HttpMethod.Post, hooks, "{\"nodeId\":" + id + ",\"userId\":" + key.UserId + ",\"tag\":\"t\"}");
        await Accepted(server, key, HttpMethod.Delete, hooks, hook);
        await Accepted(server, key, HttpMethod.Post, hooks, hook);
        string message = await Accepted(server, key, HttpMethod.Post, messages, "{\"recipientId\":" + key.UserId + ",\"subject\":\"s\",\"body\":\"b\"}");
        await Accepted(server, key, HttpMethod.Post, messages, message);
        string users = Rest.Path(TestSetup.BaseUrl, "api", "users");
        string user = await Accepted(server, key, HttpMethod.Get, Rest.Path(TestSetup.BaseUrl, "api", "users", key.UserId.ToString()));
        await Accepted(server, key, HttpMethod.Post, users, user.Replace("caller", "copied"));
        string apiKey = await Accepted(server, key, HttpMethod.Get, Rest.Path(TestSetup.BaseUrl, "api", "apikeys", key.Id.ToString()));
        await Accepted(server, key, HttpMethod.Post, Rest.Path(TestSetup.BaseUrl, "api", "apikeys"), apiKey);
    }

    [Test, Parallelizable]
    [TestCase("messages", "{\"recipientId\":1,\"subject\":\"s\",\"body\":\"b\",\"replyTransport\":\"teams\",\"externalAuthorDisplayName\":\"n\",\"teams\":{\"any\":1}}")]
    [TestCase("users", "{\"name\":\"copy\",\"email\":\"copy@example.invalid\",\"id\":1,\"enabled\":true,\"createdAt\":\"2026-01-01T00:00:00Z\",\"permissions\":[\"read\"],\"homeNodeId\":1,\"organizationId\":null}")]
    [TestCase("apikeys", "{\"userId\":1,\"permissions\":[\"read\"],\"id\":1,\"keyId\":\"k\",\"enabled\":true,\"createdAt\":\"2026-01-01T00:00:00Z\",\"lastUsedAt\":null,\"expiresAt\":null,\"plaintextKey\":null}")]
    public async Task ReadRequestBodyAsync_FieldsOfTheReadRecord_AreAccepted(string resource, string body) {
        (WebApplicationFactory<Program> factory, ApiKeyDetails key) = await Start();
        await using WebApplicationFactory<Program> server = factory;

        await Accepted(server, key, HttpMethod.Post, Rest.Path(TestSetup.BaseUrl, "api", resource), body);
    }

    [Test, Parallelizable]
    [TestCase("{\"name\":\"mcp\",\"type\":\"task\",\"status\":\"open\",\"severity\":2,\"refinement\":\"ready\",\"rootNodeId\":1,\"skipEmbedding\":true,\"access\":\"Read\"}")]
    [TestCase("{\"type\":\"task\",\"name\":\"web\",\"access\":\"Read\",\"status\":\"open\",\"x\":1.5,\"y\":-2}")]
    [TestCase("{\"type\":\"task\",\"name\":\"processor\",\"rootNodeId\":1,\"skipEmbedding\":false,\"access\":3,\"status\":\"new\"}")]
    [TestCase("{\"name\":\"gangolf\",\"type\":\"thought\",\"rootNodeId\":null,\"access\":0,\"skipEmbedding\":true}")]
    [TestCase("{\"name\":\"import\",\"type\":\"knowledge\",\"status\":null,\"severity\":null,\"refinement\":null,\"substance\":null,\"skipEmbedding\":true,\"x\":0.0,\"y\":0.0,\"rootNodeId\":1,\"ownerId\":3,\"access\":0}")]
    public async Task CreateNode_BodyOfKnownCaller_IsAccepted(string body) {
        (WebApplicationFactory<Program> factory, ApiKeyDetails key) = await Start();
        await using WebApplicationFactory<Program> server = factory;

        await Accepted(server, key, HttpMethod.Post, Nodes(), body);
    }

    [Test, Parallelizable]
    public async Task ReadRequestBodyAsync_PatchBodiesOfKnownCallers_AreAccepted() {
        (WebApplicationFactory<Program> factory, ApiKeyDetails key) = await Start();
        await using WebApplicationFactory<Program> server = factory;
        long id = await CreateNode(server, key);
        using (HttpContent content = new StringContent("text", Encoding.UTF8, "text/markdown")) {
            IHttpService http = TestSetup.HttpServiceFor(server);
            using HttpRequestMessage request = await http.CreateRequest(Rest.Path(TestSetup.BaseUrl, "api", "nodes", id.ToString(), "content"), HttpMethod.Post, null);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key.PlaintextKey);
            request.Content = content;
            using HttpResponseMessage written = await http.Send<HttpResponseMessage>(request, null);
            Assert.That(written.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        }

        await Accepted(server, key, HttpMethod.Patch, Node(id), "[{\"op\":\"replace\",\"path\":\"/status\",\"value\":\"closed\"}]", "application/json-patch+json");
        await Accepted(server, key, HttpMethod.Patch, Rest.Path(TestSetup.BaseUrl, "api", "nodes", id.ToString(), "content"),
            "[{\"unit\":\"Char\",\"start\":0,\"length\":4,\"value\":\"more\"}]");
    }

    [Test, Parallelizable]
    public async Task ReadRequestBodyAsync_UnknownField_WarnsWithRouteCallerAndNameOnly() {
        LogCapture logs = new();
        (WebApplicationFactory<Program> factory, ApiKeyDetails key) = await Start(logs);
        await using WebApplicationFactory<Program> server = factory;

        await Refused(server, key, HttpMethod.Post, Nodes(), "{\"root_node_id\":\"hidden-value\"}");

        IReadOnlyDictionary<string, object?> fields = logs.Entries.Single(e => e.Level == LogLevel.Warning && e.Fields.ContainsKey("Fields")).Fields;
        Assert.Multiple(() => {
            Assert.That(fields["Route"], Is.EqualTo("POST /api/nodes"));
            Assert.That(fields["CallerId"], Is.EqualTo(key.UserId.ToString()));
            Assert.That(fields["Fields"], Is.EqualTo("root_node_id"));
            Assert.That(logs.Messages, Has.None.Contains("hidden-value"));
        });
    }

    [Test, Parallelizable]
    public async Task CreateNode_Content_WarnsWithRouteCallerAndNameOnly() {
        LogCapture logs = new();
        (WebApplicationFactory<Program> factory, ApiKeyDetails key) = await Start(logs);
        await using WebApplicationFactory<Program> server = factory;

        await Refused(server, key, HttpMethod.Post, Nodes(), "{\"content\":\"hidden-value\"}");

        IReadOnlyDictionary<string, object?> fields = logs.Entries.Single(e => e.Level == LogLevel.Warning && e.Fields.ContainsKey("Fields")).Fields;
        Assert.Multiple(() => {
            Assert.That(fields["Route"], Is.EqualTo("POST /api/nodes"));
            Assert.That(fields["CallerId"], Is.EqualTo(key.UserId));
            Assert.That(fields["Fields"], Is.EqualTo("content"));
            Assert.That(logs.Messages, Has.None.Contains("hidden-value"));
        });
    }
}
