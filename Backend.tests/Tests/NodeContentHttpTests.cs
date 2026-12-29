using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Backend.Models.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using NUnit.Framework;
using Pooshit.AspNetCore.Services.Errors;
using Pooshit.Http;
using Pooshit.Http.Paths;
using Pooshit.Json;

namespace Backend.tests.Tests;

/// <summary>
/// HTTP-layer integration tests for GET /api/nodes/{id}/content.
///
/// Covers:
///   - Bug #175: node exists but has no content → must return 404 (data_entitynotfound),
///     not 500 (unhandled ArgumentNullException).
///   - Happy path: content uploaded → GET returns 200 with the correct bytes.
/// </summary>
[TestFixture, Parallelizable]
public class NodeContentHttpTests
{
    WebApplicationFactory<Program> factory = null!;
    IHttpService http = null!;

    [OneTimeSetUp]
    public void Setup()
    {
        factory = TestSetup.CreateTestFactory();
        http = TestSetup.HttpServiceFor(factory);
    }

    [OneTimeTearDown]
    public void TearDown()
    {
        factory.Dispose();
    }

    // -----------------------------------------------------------------------
    // Helpers
    // -----------------------------------------------------------------------

    async Task<long> CreateNodeAsync(string type = "task", string name = "ContentTestNode")
    {
        NodeDetails created = await http.Post<NodeDetails, NodeDetails>(
            $"{TestSetup.BaseUrl}/api/nodes",
            new NodeDetails { Type = type, Name = name },
            new HttpOptions());
        return created.Id!.Value;
    }

    Task<HttpResponseMessage> GetContentAsync(long nodeId)
        => http.Get<HttpResponseMessage>($"{TestSetup.BaseUrl}/api/nodes/{nodeId}/content");

    // -----------------------------------------------------------------------
    // Bug #175 — node with no content must return 404, not 500
    // -----------------------------------------------------------------------

    [Test, Parallelizable]
    public async Task GetContent_NodeExistsWithNoContent_Returns404()
    {
        long id = await CreateNodeAsync(name: "NoContentNode");

        HttpResponseMessage resp = await GetContentAsync(id);

        Assert.That((int) resp.StatusCode, Is.EqualTo(404),
            "GET /api/nodes/{id}/content for a content-less node must return 404, not 500 (bug #175)");
    }

    [Test, Parallelizable]
    public async Task GetContent_NodeExistsWithNoContent_ReturnsEntityNotFoundCode()
    {
        long id = await CreateNodeAsync(name: "NoContentNodeCode");

        HttpResponseMessage resp = await GetContentAsync(id);
        string body = await resp.Content.ReadAsStringAsync();
        ErrorResponse error = Json.Read<ErrorResponse>(body);

        Assert.That(error.Code, Is.EqualTo("data_entitynotfound"),
            "error code must be data_entitynotfound for content-less node (bug #175)");
    }

    [Test, Parallelizable]
    [Description("divoid-mcp matches this phrase in the 404 text to report a node without content (DiVoid #16222)")]
    public async Task GetContent_NodeExistsWithNoContent_ErrorTextSaysHasNoContent()
    {
        long id = await CreateNodeAsync(name: "NoContentNodeText");

        HttpResponseMessage resp = await GetContentAsync(id);
        using JsonDocument doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());

        Assert.That(doc.RootElement.GetProperty("text").GetString(), Does.Contain("has no content"));
    }

    // -----------------------------------------------------------------------
    // Positive path — upload content then retrieve it
    // -----------------------------------------------------------------------

    [Test, Parallelizable]
    public async Task GetContent_AfterUpload_Returns200WithCorrectBytes()
    {
        long id = await CreateNodeAsync(name: "ContentUploadNode");
        byte[] payload = Encoding.UTF8.GetBytes("hello content");

        using HttpClient client = factory.CreateClient();
        HttpContent uploadBody = new ByteArrayContent(payload);
        uploadBody.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/plain");
        HttpResponseMessage uploadResp = await client.PostAsync($"/api/nodes/{id}/content", uploadBody);
        Assert.That((int) uploadResp.StatusCode, Is.EqualTo(200),
            "content upload must return 200");

        HttpResponseMessage getResp = await GetContentAsync(id);
        Assert.That((int) getResp.StatusCode, Is.EqualTo(200),
            "GET content after upload must return 200");

        byte[] returned = await getResp.Content.ReadAsByteArrayAsync();
        Assert.That(returned, Is.EqualTo(payload),
            "returned bytes must match what was uploaded");
    }

    async Task<HttpResponseMessage> UploadContentAsync(long nodeId, string? contentType, byte[] payload)
    {
        using HttpRequestMessage request = await http.CreateRequest(Rest.Path(TestSetup.BaseUrl, "api/nodes", nodeId, "content"), HttpMethod.Post, null);
        request.Content = new ByteArrayContent(payload);
        if (contentType != null)
            request.Content.Headers.TryAddWithoutValidation("Content-Type", contentType);
        return await http.Send<HttpResponseMessage>(request, null);
    }

    [Test, Parallelizable]
    public async Task UploadContent_UnservableContentType_AnswersBadParameterAndKeepsContent(
        [Values(null, "garbage", "application/json,text/markdown; charset=utf-8", "text/plain, text/plain",
            "text/plain; title=\"\u00fc\"", "text/plain; title=\"a\u0001b\"", "text/plain; title=\"c\u007fd\"",
            "text/plain; title=\"e\\\u0001f\"", "text/plain garbage")] string? contentType)
    {
        long id = await CreateNodeAsync(name: "UnservableTypeNode");
        byte[] stored = Encoding.UTF8.GetBytes("stored before");
        using HttpResponseMessage seed = await UploadContentAsync(id, "text/plain", stored);
        Assert.That((int) seed.StatusCode, Is.EqualTo(200));

        using HttpResponseMessage response = await UploadContentAsync(id, contentType, Encoding.UTF8.GetBytes("refused"));

        string wire = await response.Content.ReadAsStringAsync();
        Assert.That((int) response.StatusCode, Is.EqualTo(400), wire);
        ErrorResponse error = Json.Read<ErrorResponse>(wire);
        using HttpResponseMessage read = await GetContentAsync(id);
        byte[] returned = await read.Content.ReadAsByteArrayAsync();
        Assert.Multiple(() => {
            Assert.That(error.Code, Is.EqualTo("badparameter"));
            Assert.That(error.Text, Is.EqualTo("Content-Type must be a single media type in printable ASCII, such as 'text/markdown; charset=utf-8'"));
            Assert.That((int) read.StatusCode, Is.EqualTo(200));
            Assert.That(returned, Is.EqualTo(stored));
        });
    }

    [Test, Parallelizable]
    public async Task UploadContent_ServableContentType_IsReadBackUnchanged(
        [Values("text/markdown; charset=utf-8", "text/plain; title=\"a\tb ~\"", "text/plain; title=\"a,b\"")] string contentType)
    {
        long id = await CreateNodeAsync(name: "ServableTypeNode");

        using HttpResponseMessage upload = await UploadContentAsync(id, contentType, Encoding.UTF8.GetBytes("body"));
        using HttpResponseMessage read = await GetContentAsync(id);

        Assert.Multiple(() => {
            Assert.That((int) upload.StatusCode, Is.EqualTo(200));
            Assert.That((int) read.StatusCode, Is.EqualTo(200));
            Assert.That(read.Content.Headers.NonValidated["Content-Type"].ToString(), Is.EqualTo(contentType));
        });
    }

    [Test, Parallelizable]
    public async Task UploadContent_FormContentType_StoresSentBytes(
        [Values("application/x-www-form-urlencoded", "multipart/form-data; boundary=cut")] string contentType,
        [Values("# new body", "a=1&b=%20", "--cut\r\nContent-Disposition: form-data; name=\"a\"\r\n\r\n1\r\n--cut--\r\n")] string body)
    {
        long id = await CreateNodeAsync(name: "FormTypeNode");
        byte[] payload = Encoding.UTF8.GetBytes(body);

        using HttpResponseMessage upload = await UploadContentAsync(id, contentType, payload);
        using HttpResponseMessage read = await GetContentAsync(id);

        byte[] returned = await read.Content.ReadAsByteArrayAsync();
        Assert.Multiple(() => {
            Assert.That((int) upload.StatusCode, Is.EqualTo(200));
            Assert.That((int) read.StatusCode, Is.EqualTo(200));
            Assert.That(returned, Is.EqualTo(payload));
        });
    }
}
