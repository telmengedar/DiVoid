using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Backend.Models.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using NUnit.Framework;
using Pooshit.AspNetCore.Services.Patches;
using Pooshit.Http;

namespace Backend.tests.Tests;

[TestFixture, Parallelizable]
public class NodePatchUnsupportedOpHttpTests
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

    async Task<HttpResponseMessage> PatchAsync(long nodeId, PatchOperation op)
        => await http.Patch<PatchOperation[], HttpResponseMessage>($"{TestSetup.BaseUrl}/api/nodes/{nodeId}", [op]);

    [Test]
    public async Task Patch_EmbedOp_IsRejectedLikeAnyOtherUnsupportedOp()
    {
        NodeDetails node = await http.Post<NodeDetails, NodeDetails>(
            $"{TestSetup.BaseUrl}/api/nodes",
            new NodeDetails { Type = "documentation", Name = "embed-op-target" },
            new HttpOptions());

        HttpResponseMessage copy = await PatchAsync(node.Id!.Value, new PatchOperation { Op = "copy", Path = "/name", Value = "x" });
        Assert.That(copy.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "the reference unsupported op must be rejected");

        HttpResponseMessage embed = await PatchAsync(node.Id!.Value, new PatchOperation { Op = "embed", Path = "/name", Value = "x" });

        Assert.That(embed.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(
            (await embed.Content.ReadAsStringAsync()).Replace("embed", "copy"),
            Is.EqualTo(await copy.Content.ReadAsStringAsync()));
    }
}
