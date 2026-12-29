using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Backend.Models.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using NUnit.Framework;
using Pooshit.AspNetCore.Services.Data;
using Pooshit.Http;
using Pooshit.Json;

namespace Backend.tests.Tests;

/// <summary>
/// HTTP-layer integration tests for the POST /api/nodes endpoint.
///
/// These tests verify that fields supplied on the create body are actually persisted
/// to the database and survive a subsequent GET — not merely echoed from the inbound DTO.
///
/// Auth is disabled for simplicity — persistence behaviour is orthogonal to auth.
/// </summary>
[TestFixture]
public class NodeCreateHttpTests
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

    Task<NodeDetails> PostNodeAsync(NodeDetails payload)
        => http.Post<NodeDetails, NodeDetails>(
            $"{TestSetup.BaseUrl}/api/nodes",
            payload,
            new HttpOptions());

    Task<NodeDetails> GetNodeAsync(long id)
        => http.Get<NodeDetails>(
            $"{TestSetup.BaseUrl}/api/nodes/{id}",
            new HttpOptions());

    // -----------------------------------------------------------------------
    // Bug #157 — status must survive create → GET round-trip
    // -----------------------------------------------------------------------

    [Test]
    public async Task CreateNode_WithStatus_StatusPersistedToDatabase()
    {
        // POST with status set
        NodeDetails created = await PostNodeAsync(new NodeDetails { Type = "task", Name = "StatusRoundTrip", Status = "open" });
        Assert.That(created.Id, Is.GreaterThan(0), "POST must return a valid id");

        // Re-read from a fresh GET — confirms DB row was written, not just DTO echoed
        NodeDetails fetched = await GetNodeAsync(created.Id!.Value);

        Assert.That(fetched.Status, Is.EqualTo("open"),
            "status set on POST /api/nodes must survive a subsequent GET (bug #157)");
    }

    [Test]
    public async Task CreateNode_WithStatus_CreateResponseAlsoReflectsStatus()
    {
        // The POST response itself must carry the persisted value (re-read path)
        NodeDetails created = await PostNodeAsync(new NodeDetails { Type = "task", Name = "StatusInResponse", Status = "in-progress" });

        Assert.That(created.Status, Is.EqualTo("in-progress"),
            "POST /api/nodes response must reflect the persisted status, not merely echo the input");
    }

    [Test]
    public async Task CreateNode_WithoutStatus_StatusIsNullAfterGet()
    {
        // Nodes created without a status must not default to a non-null value
        NodeDetails created = await PostNodeAsync(new NodeDetails { Type = "task", Name = "NoStatusNode" });

        NodeDetails fetched = await GetNodeAsync(created.Id!.Value);

        Assert.That(fetched.Status, Is.Null.Or.Empty,
            "nodes created without a status must have null/empty status after GET");
    }

    [Test]
    public async Task CreateNode_WithSeverity_SeverityPersistedToDatabase()
    {
        NodeDetails created = await PostNodeAsync(new NodeDetails { Type = "task", Name = "SeverityRoundTrip", Severity = 7 });
        Assert.That(created.Id, Is.GreaterThan(0), "POST must return a valid id");

        NodeDetails fetched = await GetNodeAsync(created.Id!.Value);

        Assert.That(fetched.Severity, Is.EqualTo(7),
            "severity set on POST /api/nodes must survive a subsequent GET");
    }

    [Test]
    public async Task CreateNode_WithoutSeverity_SeverityIsNullAfterGet()
    {
        NodeDetails created = await PostNodeAsync(new NodeDetails { Type = "task", Name = "NoSeverityNode" });

        NodeDetails fetched = await GetNodeAsync(created.Id!.Value);

        Assert.That(fetched.Severity, Is.Null,
            "nodes created without a severity must have null severity after GET (no server-side default)");
    }

    [Test]
    public async Task CreateNode_WithRefinement_RefinementPersistedToDatabase()
    {
        NodeDetails created = await PostNodeAsync(new NodeDetails { Type = "task", Name = "RefinementRoundTrip", Refinement = "alpha" });
        Assert.That(created.Id, Is.GreaterThan(0), "POST must return a valid id");

        NodeDetails fetched = await GetNodeAsync(created.Id!.Value);

        Assert.That(fetched.Refinement, Is.EqualTo("alpha"),
            "refinement set on POST /api/nodes must survive a subsequent GET");
    }

    [Test]
    public async Task CreateNode_WithoutRefinement_RefinementIsNullAfterGet()
    {
        NodeDetails created = await PostNodeAsync(new NodeDetails { Type = "task", Name = "NoRefinementNode" });

        NodeDetails fetched = await GetNodeAsync(created.Id!.Value);

        Assert.That(fetched.Refinement, Is.Null,
            "nodes created without a refinement must have null refinement after GET (no server-side default)");
    }

    [Test]
    [Description("DiVoid #22474: skipEmbedding supplied on create is persisted and read back on GET")]
    public async Task CreateNode_WithSkipEmbedding_ReturnedOnGet()
    {
        NodeDetails created = await PostNodeAsync(new NodeDetails { Type = "session-log", Name = "SkipRoundTrip", SkipEmbedding = true });

        NodeDetails fetched = await GetNodeAsync(created.Id!.Value);

        Assert.That(fetched.SkipEmbedding, Is.True);
    }

    [Test]
    [Description("DiVoid #22474: a node created without skipEmbedding reads back false")]
    public async Task CreateNode_WithoutSkipEmbedding_ReturnsFalseOnGet()
    {
        NodeDetails created = await PostNodeAsync(new NodeDetails { Type = "task", Name = "NoSkip" });

        NodeDetails fetched = await GetNodeAsync(created.Id!.Value);

        Assert.That(fetched.SkipEmbedding, Is.False);
    }

    async Task<NodeDetails> ListSingleAsync(long id, string fields)
    {
        HttpResponseMessage resp = await http.Get<HttpResponseMessage>($"{TestSetup.BaseUrl}/api/nodes?id={id}{fields}");
        Page<NodeDetails> page = Json.Read<Page<NodeDetails>>(await resp.Content.ReadAsStringAsync());
        return page.Result.Single();
    }

    [Test]
    [Description("DiVoid #22474: a list asks for skipEmbedding with ?fields= and gets the stored flag")]
    public async Task List_WithFieldsSkipEmbedding_ReturnsFlag()
    {
        NodeDetails created = await PostNodeAsync(new NodeDetails { Type = "session-log", Name = "SkipListed", SkipEmbedding = true });

        NodeDetails listed = await ListSingleAsync(created.Id!.Value, "&fields=id,skipEmbedding");

        Assert.That(listed.SkipEmbedding, Is.True);
    }

    [Test]
    [Description("DiVoid #22474: a list without ?fields= does not carry skipEmbedding")]
    public async Task List_DefaultFields_OmitSkipEmbedding()
    {
        NodeDetails created = await PostNodeAsync(new NodeDetails { Type = "session-log", Name = "SkipNotDefault", SkipEmbedding = true });

        NodeDetails listed = await ListSingleAsync(created.Id!.Value, string.Empty);

        Assert.That(listed.SkipEmbedding, Is.Null);
    }
}
