using System.Net;
using Backend.Models.Nodes;
using Backend.Services.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Pooshit.AspNetCore.Services.Patches;
using Pooshit.Http;
using Pooshit.Http.Paths;
using Pooshit.Json;

namespace Backend.tests.Tests;

/// <summary>Checks a node list answers with the loaded fields only and with complete adjacency for any field list.</summary>
[TestFixture, Parallelizable]
public class NodeListFieldsProjectionHttpTests {
    const long Owner = 7;

    static async Task<(long Node, long Neighbour)> Seed(WebApplicationFactory<Program> factory) {
        INodeService nodes = factory.Services.GetRequiredService<INodeService>();
        long node = (await nodes.CreateNode(new NodeDetails { Type = "task", Name = "subject" }, Owner, true)).Id!.Value;
        long neighbour = (await nodes.CreateNode(new NodeDetails { Type = "task", Name = "neighbour" }, Owner, true)).Id!.Value;
        await nodes.LinkNodes(node, neighbour, Owner, true);
        return (node, neighbour);
    }

    static async Task<Dictionary<string, object>> Row(WebApplicationFactory<Program> factory, string selector, object value, params string[] fields) {
        QueryParameters query = new();
        query.Add(selector, value.ToString());
        foreach (string field in fields)
            query.Add("fields", field);
        using HttpResponseMessage response = await TestSetup.HttpServiceFor(factory).Get<HttpResponseMessage>(Rest.PathQuery(query, TestSetup.BaseUrl, "api", "nodes"));
        string body = await response.Content.ReadAsStringAsync();
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), body);
        return Json.Read<Page<Dictionary<string, object>>>(body).Result.Single();
    }

    static object Selector(string selector, long node) => selector == "path" ? $"[id:{node}]" : node;

    /// <summary>Checks a row carries the requested fields, plus the id where adjacency is requested.</summary>
    /// <param name="selector">The query parameter which selects the node.</param>
    /// <param name="fields">The requested fields.</param>
    /// <param name="keys">The keys the row has to carry.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase("id", new[] { "name" }, new[] { "name" })]
    [TestCase("id", new[] { "id", "name" }, new[] { "id", "name" })]
    [TestCase("id", new[] { "ownerId" }, new[] { "ownerId" })]
    [TestCase("id", new[] { "links" }, new[] { "id", "links" })]
    [TestCase("id", new[] { "name", "linkDetails" }, new[] { "id", "name", "linkDetails" })]
    [TestCase("path", new[] { "name" }, new[] { "name" })]
    [TestCase("path", new[] { "name", "links" }, new[] { "id", "name", "links" })]
    [Parallelizable]
    public async Task ListPaged_FieldSubset_ReturnsOnlyLoadedFields(string selector, string[] fields, string[] keys) {
        using WebApplicationFactory<Program> factory = TestSetup.CreateTestFactory();
        (long node, long _) = await Seed(factory);

        Dictionary<string, object> row = await Row(factory, selector, Selector(selector, node), fields);

        Assert.That(row.Keys, Is.EquivalentTo(keys));
    }

    /// <summary>Checks inline links are complete when the id is not requested.</summary>
    /// <param name="selector">The query parameter which selects the node.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase("id")]
    [TestCase("path")]
    [Parallelizable]
    public async Task ListPaged_LinksWithoutIdField_ReturnsSeededNeighbour(string selector) {
        using WebApplicationFactory<Program> factory = TestSetup.CreateTestFactory();
        (long node, long neighbour) = await Seed(factory);

        Dictionary<string, object> row = await Row(factory, selector, Selector(selector, node), "name", "links");

        Assert.That((object[]) row["links"], Is.EqualTo(new object[] { neighbour }));
        Assert.That(row["id"], Is.EqualTo(node));
    }

    /// <summary>Checks inline link details are complete when the id is not requested.</summary>
    /// <param name="selector">The query parameter which selects the node.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase("id")]
    [TestCase("path")]
    [Parallelizable]
    public async Task ListPaged_LinkDetailsWithoutIdField_ReturnsSeededEdge(string selector) {
        using WebApplicationFactory<Program> factory = TestSetup.CreateTestFactory();
        (long node, long neighbour) = await Seed(factory);

        Dictionary<string, object> row = await Row(factory, selector, Selector(selector, node), "name", "linkDetails");

        Dictionary<string, object> edge = (Dictionary<string, object>) ((object[]) row["linkDetails"]).Single();
        Assert.That(edge["sourceId"], Is.EqualTo(node));
        Assert.That(edge["targetId"], Is.EqualTo(neighbour));
    }

    /// <summary>Checks a field named in another letter case is answered like its canonical name.</summary>
    /// <param name="selector">The query parameter which selects the node.</param>
    /// <param name="field">The requested field.</param>
    /// <param name="keys">The keys the row has to carry.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase("id", "Content", new[] { "content", "contentType" })]
    [TestCase("id", "CONTENT", new[] { "content", "contentType" })]
    [TestCase("id", "Links", new[] { "id", "links" })]
    [TestCase("id", "LINKDETAILS", new[] { "id", "linkDetails" })]
    [TestCase("id", "ContentType", new[] { "contentType" })]
    [TestCase("id", "rootnodeid", new[] { "rootNodeId" })]
    [TestCase("id", "OWNERID", new[] { "ownerId" })]
    [TestCase("id", "skipembedding", new[] { "skipEmbedding" })]
    [TestCase("id", "LastUpdate", new[] { "lastUpdate" })]
    [TestCase("path", "Content", new[] { "content", "contentType" })]
    [TestCase("path", "Links", new[] { "id", "links" })]
    [TestCase("path", "linkdetails", new[] { "id", "linkDetails" })]
    [TestCase("path", "ROOTNODEID", new[] { "rootNodeId" })]
    [Parallelizable]
    public async Task ListPaged_FieldInOtherCase_AnswersField(string selector, string field, string[] keys) {
        using WebApplicationFactory<Program> factory = TestSetup.CreateTestFactory();
        (long node, long neighbour) = await Seed(factory);
        INodeService nodes = factory.Services.GetRequiredService<INodeService>();
        using MemoryStream content = new("seeded"u8.ToArray());
        await nodes.UploadContent(node, "text/plain", content, Owner, true);
        await nodes.Patch(node, [new PatchOperation { Op = "replace", Path = "/rootNodeId", Value = neighbour }], Owner, true, CancellationToken.None);

        Dictionary<string, object> row = await Row(factory, selector, Selector(selector, node), field);

        Assert.That(row.Keys, Is.EquivalentTo(keys));
    }

    /// <summary>Checks the default projection carries the stored id and owner.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task ListPaged_DefaultFields_CarriesStoredIdAndOwner() {
        using WebApplicationFactory<Program> factory = TestSetup.CreateTestFactory();
        (long node, long _) = await Seed(factory);

        Dictionary<string, object> row = await Row(factory, "id", node);

        Assert.That(row["id"], Is.EqualTo(node));
        Assert.That(row["ownerId"], Is.EqualTo(Owner));
    }
}
