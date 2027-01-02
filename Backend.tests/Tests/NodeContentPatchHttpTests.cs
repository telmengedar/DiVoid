using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Backend.Models.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using NUnit.Framework;
using Pooshit.AspNetCore.Services.Errors;
using Pooshit.Http;
using Pooshit.Json;

namespace Backend.tests.Tests;

/// <summary>
/// HTTP-layer integration tests for PATCH /api/nodes/{id}/content.
///
/// verifies the end-to-end wire contract an MCP client uses: JSON edit list in, edited bytes
/// persisted, and the anti-corruption faults surfaced as 400 / 404 rather than 500.
/// </summary>
[TestFixture, Parallelizable]
public class NodeContentPatchHttpTests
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

    async Task<long> CreateNodeAsync(string name = "PatchContentNode")
    {
        NodeDetails created = await http.Post<NodeDetails, NodeDetails>(
            $"{TestSetup.BaseUrl}/api/nodes",
            new NodeDetails { Type = "task", Name = name },
            new HttpOptions());
        return created.Id!.Value;
    }

    async Task UploadAsync(long nodeId, string content, string contentType = "text/plain")
    {
        using HttpClient client = factory.CreateClient();
        HttpContent body = new ByteArrayContent(Encoding.UTF8.GetBytes(content));
        body.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
        HttpResponseMessage resp = await client.PostAsync($"/api/nodes/{nodeId}/content", body);
        Assert.That((int) resp.StatusCode, Is.EqualTo(200), "precondition: content upload must succeed");
    }

    async Task<HttpResponseMessage> PatchContentAsync(long nodeId, string editsJson)
    {
        using HttpClient client = factory.CreateClient();
        HttpRequestMessage request = new(HttpMethod.Patch, $"/api/nodes/{nodeId}/content")
        {
            Content = new StringContent(editsJson, Encoding.UTF8, "application/json")
        };
        return await client.SendAsync(request);
    }

    async Task<string> GetContentStringAsync(long nodeId)
    {
        using HttpClient client = factory.CreateClient();
        HttpResponseMessage resp = await client.GetAsync($"/api/nodes/{nodeId}/content");
        return await resp.Content.ReadAsStringAsync();
    }

    [Test, Parallelizable]
    public async Task PatchContent_ReplaceLine_PersistsEditedContent()
    {
        long id = await CreateNodeAsync();
        await UploadAsync(id, "alpha\nbravo\ncharlie\n");

        HttpResponseMessage resp = await PatchContentAsync(id,
            """[ { "unit": "line", "start": 1, "length": 1, "value": "BRAVO\n" } ]""");

        Assert.That((int) resp.StatusCode, Is.EqualTo(200));
        Assert.That(await GetContentStringAsync(id), Is.EqualTo("alpha\nBRAVO\ncharlie\n"));
    }

    [Test, Parallelizable]
    public async Task PatchContent_ReplaceCharRange_PersistsEditedContent()
    {
        long id = await CreateNodeAsync();
        await UploadAsync(id, "hello world");

        HttpResponseMessage resp = await PatchContentAsync(id,
            """[ { "unit": "char", "start": 0, "length": 5, "value": "HELLO" } ]""");

        Assert.That((int) resp.StatusCode, Is.EqualTo(200));
        Assert.That(await GetContentStringAsync(id), Is.EqualTo("HELLO world"));
    }

    [Test, Parallelizable]
    public async Task PatchContent_MultipleEdits_AppliedAgainstOriginalFrame()
    {
        long id = await CreateNodeAsync();
        await UploadAsync(id, "0123456789");

        HttpResponseMessage resp = await PatchContentAsync(id,
            """[ { "unit": "char", "start": 0, "length": 2, "value": "AA" }, { "unit": "char", "start": 5, "length": 2, "value": "BB" } ]""");

        Assert.That((int) resp.StatusCode, Is.EqualTo(200));
        Assert.That(await GetContentStringAsync(id), Is.EqualTo("AA234BB789"));
    }

    [Test, Parallelizable]
    public async Task PatchContent_NonExistentNode_Returns404()
    {
        HttpResponseMessage resp = await PatchContentAsync(999999,
            """[ { "unit": "char", "start": 0, "length": 1, "value": "x" } ]""");
        Assert.That((int) resp.StatusCode, Is.EqualTo(404));
    }

    [Test, Parallelizable]
    public async Task PatchContent_NodeWithNoContent_Returns404()
    {
        long id = await CreateNodeAsync(name: "NoContentForPatch");
        HttpResponseMessage resp = await PatchContentAsync(id,
            """[ { "unit": "char", "start": 0, "length": 0, "value": "x" } ]""");
        Assert.That((int) resp.StatusCode, Is.EqualTo(404));
    }

    [Test, Parallelizable]
    [Description("divoid-mcp matches this phrase in the 404 text to report a node without content (DiVoid #16222)")]
    public async Task PatchContent_NodeWithNoContent_ErrorTextSaysHasNoContent()
    {
        long id = await CreateNodeAsync(name: "NoContentForPatchText");
        HttpResponseMessage resp = await PatchContentAsync(id,
            """[ { "unit": "char", "start": 0, "length": 0, "value": "x" } ]""");
        using JsonDocument doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());

        Assert.That(doc.RootElement.GetProperty("text").GetString(), Does.Contain("has no content"));
    }

    [Test, Parallelizable]
    public async Task PatchContent_OutOfRange_Returns400AndLeavesContentUntouched()
    {
        long id = await CreateNodeAsync();
        await UploadAsync(id, "abc");

        HttpResponseMessage resp = await PatchContentAsync(id,
            """[ { "unit": "char", "start": 2, "length": 99, "value": "x" } ]""");

        Assert.That((int) resp.StatusCode, Is.EqualTo(400));
        string body = await resp.Content.ReadAsStringAsync();
        ErrorResponse error = Json.Read<ErrorResponse>(body);
        Assert.That(error.Code, Is.EqualTo("badparameter"));
        Assert.That(await GetContentStringAsync(id), Is.EqualTo("abc"),
            "a rejected edit must not mutate the stored content");
    }

    [Test, Parallelizable]
    public async Task PatchContent_NonTextContent_Returns400()
    {
        long id = await CreateNodeAsync();
        await UploadAsync(id, "binaryish", "application/octet-stream");

        HttpResponseMessage resp = await PatchContentAsync(id,
            """[ { "unit": "char", "start": 0, "length": 1, "value": "x" } ]""");

        Assert.That((int) resp.StatusCode, Is.EqualTo(400));
    }

    [Test, Parallelizable]
    public async Task PatchContent_OverlappingEdits_Returns400()
    {
        long id = await CreateNodeAsync();
        await UploadAsync(id, "abcdefgh");

        HttpResponseMessage resp = await PatchContentAsync(id,
            """[ { "unit": "char", "start": 0, "length": 5, "value": "x" }, { "unit": "char", "start": 3, "length": 3, "value": "y" } ]""");

        Assert.That((int) resp.StatusCode, Is.EqualTo(400));
    }

    static ContentEdit Edit(ContentEditUnit unit, int start, int length, string value, string? expected)
        => new() { Unit = unit, Start = start, Length = length, Value = value, Expected = expected! };

    Task<HttpResponseMessage> PatchContentAsync(long nodeId, params ContentEdit[] edits)
        => PatchContentAsync(nodeId, Json.WriteString(edits, JsonOptions.RestApi));

    static async Task<ErrorResponse> RefusalAsync(HttpResponseMessage response)
    {
        Assert.That((int) response.StatusCode, Is.EqualTo(400));
        ErrorResponse error = Json.Read<ErrorResponse>(await response.Content.ReadAsStringAsync());
        Assert.That(error.Code, Is.EqualTo("badparameter"));
        return error;
    }

    [TestCase("", "a\n", "z\n", 1, "a", true)]
    [TestCase("", "a\n", "z\n", 1, "a\n", true)]
    [TestCase("", "a\r\n", "z\n", 1, "a", true)]
    [TestCase("", "a\r\n", "z\n", 1, "a\r", true)]
    [TestCase("", "a\r\n", "z\n", 1, "a\n", true)]
    [TestCase("", "a\r\n", "z\n", 1, "a\r\n", true)]
    [TestCase("", "a\r\nb\r\n", "z\n", 2, "a\nb", true)]
    [TestCase("z\n", "a", "", 1, "a", true)]
    [TestCase("z\n", "a", "", 1, "a\n", true)]
    [TestCase("z\n", "a", "", 1, "a\r\n", true)]
    [TestCase("", "\n", "z\n", 1, "", true)]
    [TestCase("", "a\n\n", "z\n", 2, "a\n", true)]
    [TestCase("", "a\n\n", "z\n", 2, "a\n\n", true)]
    [TestCase("", "a\n\n", "z\n", 2, "a", false)]
    [TestCase("", "a\n", "z\n", 1, "A", false)]
    [TestCase("", "a\n", "z\n", 1, "a ", false)]
    [TestCase("", "a\n", "z\n", 1, "", false)]
    [TestCase("", "a\n", "z\n", 1, "a\n\n", false)]
    [TestCase("z\n", "a", "", 1, "a\n\n", false)]
    [TestCase("", "a\rb\n", "z\n", 1, "a\rb", true)]
    [TestCase("", "a\rb\n", "z\n", 1, "ab", false)]
    [TestCase("", "ab\n", "z\n", 1, "a\rb", false)]
    [TestCase("z\n", "a\r", "", 1, "a", false)]
    [TestCase("z\n", "a\r", "", 1, "a\n", false)]
    [Parallelizable]
    public async Task PatchContent_ExpectedLines_MatchRules(string prefix, string addressed, string suffix, int length, string expected, bool matches)
    {
        long id = await CreateNodeAsync();
        await UploadAsync(id, prefix + addressed + suffix);

        HttpResponseMessage resp = await PatchContentAsync(id,
            Edit(ContentEditUnit.Line, prefix.Length == 0 ? 0 : 1, length, "X\n", expected));

        if (matches)
            Assert.That((int) resp.StatusCode, Is.EqualTo(200));
        else
            await RefusalAsync(resp);
        Assert.That(await GetContentStringAsync(id), Is.EqualTo(matches ? prefix + "X\n" + suffix : prefix + addressed + suffix));
    }

    [Test, Parallelizable]
    public async Task PatchContent_ExpectedChars_IsExact()
    {
        long id = await CreateNodeAsync();
        await UploadAsync(id, "ab\r\ncd");

        await RefusalAsync(await PatchContentAsync(id, Edit(ContentEditUnit.Char, 0, 4, "x", "ab")));
        await RefusalAsync(await PatchContentAsync(id, Edit(ContentEditUnit.Char, 0, 4, "x", "ab\n")));
        await RefusalAsync(await PatchContentAsync(id, Edit(ContentEditUnit.Char, 0, 4, "x", "AB\r\n")));
        await RefusalAsync(await PatchContentAsync(id, Edit(ContentEditUnit.Char, 4, 0, "x", "d")));
        Assert.That(await GetContentStringAsync(id), Is.EqualTo("ab\r\ncd"));

        HttpResponseMessage resp = await PatchContentAsync(id,
            Edit(ContentEditUnit.Char, 0, 4, "x", "ab\r\n"),
            Edit(ContentEditUnit.Char, 4, 0, "y", "c"));

        Assert.That((int) resp.StatusCode, Is.EqualTo(200));
        Assert.That(await GetContentStringAsync(id), Is.EqualTo("xycd"));
    }

    [Test, Parallelizable]
    public async Task PatchContent_OneMismatchInBatch_WritesNothing()
    {
        long id = await CreateNodeAsync();
        await UploadAsync(id, "a\nb\nc\n");

        ErrorResponse error = await RefusalAsync(await PatchContentAsync(id,
            Edit(ContentEditUnit.Line, 0, 1, "A\n", "a"),
            Edit(ContentEditUnit.Line, 1, 1, "B\n", "not b"),
            Edit(ContentEditUnit.Line, 2, 1, "C\n", null)));

        Assert.That(error.Text, Does.Contain("edits[1]").And.Contain("Nothing was written"));
        Assert.That(await GetContentStringAsync(id), Is.EqualTo("a\nb\nc\n"));
    }

    [Test, Parallelizable]
    public async Task PatchContent_MismatchAnswer_DoesNotContainStoredText()
    {
        long id = await CreateNodeAsync();
        await UploadAsync(id, "kept-paragraph\n");

        HttpResponseMessage resp = await PatchContentAsync(id, Edit(ContentEditUnit.Line, 0, 1, "x\n", "something else"));
        string body = await resp.Content.ReadAsStringAsync();

        Assert.That((int) resp.StatusCode, Is.EqualTo(400));
        Assert.That(body, Does.Contain("differs from").And.Not.Contain("kept-paragraph"));
    }

    [Test, Parallelizable]
    public async Task PatchContent_InsertExpected_ComparesLineAtStart()
    {
        long id = await CreateNodeAsync();
        await UploadAsync(id, "a\nb\n");

        await RefusalAsync(await PatchContentAsync(id, Edit(ContentEditUnit.Line, 1, 0, "x\n", "a")));
        await RefusalAsync(await PatchContentAsync(id, Edit(ContentEditUnit.Line, 3, 0, "x\n", "b")));
        Assert.That(await GetContentStringAsync(id), Is.EqualTo("a\nb\n"));

        HttpResponseMessage before = await PatchContentAsync(id, Edit(ContentEditUnit.Line, 1, 0, "x\n", "b"));
        HttpResponseMessage atEnd = await PatchContentAsync(id, Edit(ContentEditUnit.Line, 4, 0, "end", ""));

        Assert.That((int) before.StatusCode, Is.EqualTo(200));
        Assert.That((int) atEnd.StatusCode, Is.EqualTo(200));
        Assert.That(await GetContentStringAsync(id), Is.EqualTo("a\nx\nb\nend"));
    }

    [Test, Parallelizable]
    public async Task PatchContent_NullExpected_WritesWithoutCheck()
    {
        long id = await CreateNodeAsync();
        await UploadAsync(id, "abc");

        HttpResponseMessage resp = await PatchContentAsync(id,
            """[ { "unit": "char", "start": 0, "length": 1, "value": "x", "expected": null } ]""");

        Assert.That((int) resp.StatusCode, Is.EqualTo(200));
        Assert.That(await GetContentStringAsync(id), Is.EqualTo("xbc"));
    }
}
