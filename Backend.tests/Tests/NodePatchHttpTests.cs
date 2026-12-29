using System.Net.Http;
using Backend.Models.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using NUnit.Framework;
using Pooshit.AspNetCore.Services.Errors;
using Pooshit.AspNetCore.Services.Patches;
using Pooshit.Http;
using Pooshit.Json;

namespace Backend.tests.Tests;

/// <summary>
/// HTTP-layer integration tests for the PATCH /api/nodes/{id} endpoint.
///
/// These tests verify that client-input errors (bad patch paths) produce HTTP 400 with
/// the standard error-response body, rather than falling through to HTTP 500.
///
/// Auth is disabled for simplicity — the error-mapping logic is orthogonal to auth.
/// </summary>
[TestFixture]
public class NodePatchHttpTests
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

    async Task<long> CreateNodeAsync(string type = "task", string name = "TestNode")
    {
        NodeDetails created = await http.Post<NodeDetails, NodeDetails>(
            $"{TestSetup.BaseUrl}/api/nodes",
            new NodeDetails { Type = type, Name = name },
            new HttpOptions());
        return created.Id!.Value;
    }

    Task<HttpResponseMessage> PatchAsync(string url, PatchOperation[] ops)
        => http.Patch<PatchOperation[], HttpResponseMessage>(url, ops);

    // -----------------------------------------------------------------------
    // 200 happy paths must keep working
    // -----------------------------------------------------------------------

    [Test]
    public async Task Patch_ValidPath_Name_Returns200()
    {
        long id = await CreateNodeAsync(name: "OriginalName");
        PatchOperation[] ops = [new() { Op = "replace", Path = "/name", Value = "UpdatedName" }];
        HttpResponseMessage resp = await PatchAsync($"{TestSetup.BaseUrl}/api/nodes/{id}", ops);
        Assert.That((int) resp.StatusCode, Is.EqualTo(200));
    }

    [Test]
    public async Task Patch_ValidPath_Status_Returns200()
    {
        long id = await CreateNodeAsync();
        PatchOperation[] ops = [new() { Op = "replace", Path = "/status", Value = "open" }];
        HttpResponseMessage resp = await PatchAsync($"{TestSetup.BaseUrl}/api/nodes/{id}", ops);
        Assert.That((int) resp.StatusCode, Is.EqualTo(200));
    }

    [Test]
    public async Task Patch_ValidPath_Severity_Returns200AndPersistsValue()
    {
        long id = await CreateNodeAsync();
        PatchOperation[] ops = [new() { Op = "replace", Path = "/severity", Value = 5 }];
        HttpResponseMessage resp = await PatchAsync($"{TestSetup.BaseUrl}/api/nodes/{id}", ops);
        Assert.That((int) resp.StatusCode, Is.EqualTo(200),
            "PATCH replace /severity must succeed because Severity is [AllowPatch]");

        NodeDetails fetched = await http.Get<NodeDetails>(
            $"{TestSetup.BaseUrl}/api/nodes/{id}",
            new HttpOptions());
        Assert.That(fetched.Severity, Is.EqualTo(5),
            "severity set via PATCH must survive a subsequent GET");
    }

    [Test]
    public async Task Patch_Severity_ReplaceNull_ClearsValue()
    {
        long id = await CreateNodeAsync();
        PatchOperation[] setOps = [new() { Op = "replace", Path = "/severity", Value = 3 }];
        await PatchAsync($"{TestSetup.BaseUrl}/api/nodes/{id}", setOps);

        PatchOperation[] clearOps = [new() { Op = "replace", Path = "/severity", Value = null }];
        HttpResponseMessage clearResp = await PatchAsync($"{TestSetup.BaseUrl}/api/nodes/{id}", clearOps);
        Assert.That((int) clearResp.StatusCode, Is.EqualTo(200),
            "replace /severity with null must succeed because the column is nullable");

        NodeDetails fetched = await http.Get<NodeDetails>(
            $"{TestSetup.BaseUrl}/api/nodes/{id}",
            new HttpOptions());
        Assert.That(fetched.Severity, Is.Null,
            "replace /severity -> null is the canonical clear verb; the column must round-trip to null");
    }

    // -----------------------------------------------------------------------
    // 404 — node does not exist
    // -----------------------------------------------------------------------

    [Test]
    public async Task Patch_NonExistentNode_Returns404()
    {
        PatchOperation[] ops = [new() { Op = "replace", Path = "/status", Value = "open" }];
        HttpResponseMessage resp = await PatchAsync($"{TestSetup.BaseUrl}/api/nodes/999999", ops);
        Assert.That((int) resp.StatusCode, Is.EqualTo(404));
    }

    // -----------------------------------------------------------------------
    // 400 — property exists but is not [AllowPatch]
    // -----------------------------------------------------------------------

    [Test]
    public async Task Patch_NonAllowPatchedProperty_TypeId_Returns400()
    {
        long id = await CreateNodeAsync();
        PatchOperation[] ops = [new() { Op = "replace", Path = "/typeid", Value = 99L }];
        HttpResponseMessage resp = await PatchAsync($"{TestSetup.BaseUrl}/api/nodes/{id}", ops);
        Assert.That((int) resp.StatusCode, Is.EqualTo(400),
            "Patching a property that exists but lacks [AllowPatch] must return 400, not 500");
    }

    [Test]
    public async Task Patch_NonAllowPatchedProperty_TypeId_ReturnsErrorBody()
    {
        long id = await CreateNodeAsync();
        PatchOperation[] ops = [new() { Op = "replace", Path = "/typeid", Value = 99L }];
        HttpResponseMessage resp = await PatchAsync($"{TestSetup.BaseUrl}/api/nodes/{id}", ops);
        string body = await resp.Content.ReadAsStringAsync();
        ErrorResponse error = Json.Read<ErrorResponse>(body);
        Assert.That(error.Code, Is.EqualTo("badparameter"));
    }

    // -----------------------------------------------------------------------
    // 400 — path does not map to any property
    // -----------------------------------------------------------------------

    [Test]
    public async Task Patch_NonExistentPath_Returns400()
    {
        long id = await CreateNodeAsync();
        PatchOperation[] ops = [new() { Op = "replace", Path = "/banana", Value = "yes" }];
        HttpResponseMessage resp = await PatchAsync($"{TestSetup.BaseUrl}/api/nodes/{id}", ops);
        Assert.That((int) resp.StatusCode, Is.EqualTo(400),
            "Patching a path that resolves to no property must return 400, not 500 or 404");
    }

    [Test]
    public async Task Patch_NonExistentPath_ReturnsErrorBody()
    {
        long id = await CreateNodeAsync();
        PatchOperation[] ops = [new() { Op = "replace", Path = "/banana", Value = "yes" }];
        HttpResponseMessage resp = await PatchAsync($"{TestSetup.BaseUrl}/api/nodes/{id}", ops);
        string body = await resp.Content.ReadAsStringAsync();
        ErrorResponse error = Json.Read<ErrorResponse>(body);
        Assert.That(error.Code, Is.EqualTo("badparameter"));
    }

    [Test]
    public async Task Patch_TypePath_Returns200AndUpdatesType()
    {
        long id = await CreateNodeAsync(type: "task");
        PatchOperation[] ops = [new() { Op = "replace", Path = "/type", Value = "bug" }];
        HttpResponseMessage resp = await PatchAsync($"{TestSetup.BaseUrl}/api/nodes/{id}", ops);
        Assert.That((int) resp.StatusCode, Is.EqualTo(200),
            "PATCH /type to an existing type name must return 200 (retype is supported via the /type special-case)");

        NodeDetails fetched = await http.Get<NodeDetails>(
            $"{TestSetup.BaseUrl}/api/nodes/{id}",
            new HttpOptions());
        Assert.That(fetched.Type, Is.EqualTo("bug"),
            "the retyped node must read back with the new type on a subsequent GET");
    }

    [Test]
    [Description("DiVoid #22474: skipEmbedding is patchable and reads back on GET")]
    public async Task Patch_ReplaceSkipEmbedding_ReturnedOnGet()
    {
        long id = await CreateNodeAsync();
        PatchOperation[] ops = [new() { Op = "replace", Path = "/skipEmbedding", Value = true }];

        HttpResponseMessage resp = await PatchAsync($"{TestSetup.BaseUrl}/api/nodes/{id}", ops);
        NodeDetails fetched = await http.Get<NodeDetails>($"{TestSetup.BaseUrl}/api/nodes/{id}", new HttpOptions());

        Assert.Multiple(() => {
            Assert.That((int) resp.StatusCode, Is.EqualTo(200));
            Assert.That(fetched.SkipEmbedding, Is.True);
        });
    }
}
