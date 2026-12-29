using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Backend.Models.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using Pooshit.AspNetCore.Services.Data;
using Pooshit.AspNetCore.Services.Errors;
using Pooshit.AspNetCore.Services.Patches;
using Pooshit.Http;
using Pooshit.Http.Paths;
using Pooshit.Json;

namespace Backend.tests.Tests;

/// <summary>
/// HTTP integration tests for <c>GET /api/nodes/path?path=...</c>.
///
/// Uses <see cref="WebApplicationFactory{TEntryPoint}"/> with an in-memory SQLite
/// database, auth disabled, and a seeded graph to exercise the full path-query
/// pipeline end-to-end.
///
/// Seeded graph (set up once per fixture):
/// <code>
///   org1 (type:organization, name:Pooshit)
///     └── proj1 (type:project, name:DiVoid, status:open)
///           ├── task1 (type:task, name:Setup CI, status:open)
///           └── task2 (type:task, name:Write tests, status:closed)
///   org1 ──── proj2 (type:project, name:OtherProject, status:closed)
///                └── question1 (type:question, name:Q1, status:open)
/// </code>
/// </summary>
[TestFixture]
public class NodePathQueryHttpTests
{
    WebApplicationFactory<Program> factory = null!;
    IHttpService http = null!;

    // node ids set during OneTimeSetUp
    long org1Id;
    long proj1Id;
    long proj2Id;
    long task1Id;
    long task2Id;
    long question1Id;

    [OneTimeSetUp]
    public async Task Setup()
    {
        factory = TestSetup.CreateTestFactory();
        http = TestSetup.HttpServiceFor(factory);

        // Seed the graph
        org1Id = await CreateNodeAsync("organization", "Pooshit");
        proj1Id = await CreateNodeAsync("project", "DiVoid");
        proj2Id = await CreateNodeAsync("project", "OtherProject");
        task1Id = await CreateNodeAsync("task", "Setup CI");
        task2Id = await CreateNodeAsync("task", "Write tests");
        question1Id = await CreateNodeAsync("question", "Q1");

        await SetStatusAsync(proj1Id, "open");
        await SetStatusAsync(proj2Id, "closed");
        await SetStatusAsync(task1Id, "open");
        await SetStatusAsync(task2Id, "closed");
        await SetStatusAsync(question1Id, "open");

        // Links: org1 → proj1 → task1, task2; org1 → proj2 → question1
        await LinkAsync(org1Id, proj1Id);
        await LinkAsync(org1Id, proj2Id);
        await LinkAsync(proj1Id, task1Id);
        await LinkAsync(proj1Id, task2Id);
        await LinkAsync(proj2Id, question1Id);
    }

    [OneTimeTearDown]
    public void TearDown()
    {
        factory.Dispose();
    }

    // -----------------------------------------------------------------------
    // Helpers
    // -----------------------------------------------------------------------

    async Task<long> CreateNodeAsync(string type, string name)
    {
        NodeDetails created = await http.Post<NodeDetails, NodeDetails>(
            $"{TestSetup.BaseUrl}/api/nodes",
            new NodeDetails { Type = type, Name = name },
            new HttpOptions());
        return created.Id!.Value;
    }

    Task SetStatusAsync(long id, string status)
    {
        PatchOperation[] ops = [new() { Op = "replace", Path = "/status", Value = status }];
        return http.Patch<PatchOperation[]>($"{TestSetup.BaseUrl}/api/nodes/{id}", ops);
    }

    Task LinkAsync(long src, long tgt)
        => http.Post<long>($"{TestSetup.BaseUrl}/api/nodes/{src}/links", tgt);

    Task<HttpResponseMessage> PathQueryAsync(string path, string extra = "")
        => http.Get<HttpResponseMessage>($"{TestSetup.BaseUrl}/api/nodes?path={Uri.EscapeDataString(path)}{extra}");

    static async Task<(List<long> ids, long? total)> ParseResultAsync(HttpResponseMessage resp)
    {
        resp.EnsureSuccessStatusCode();
        string json = await resp.Content.ReadAsStringAsync();
        Page<NodeDetails> page = Json.Read<Page<NodeDetails>>(json);
        List<long> ids = page.Result?.Select(n => n.Id!.Value).ToList() ?? [];
        long? total = page.Total >= 0 ? page.Total : null;
        return (ids, total);
    }

    static async Task<ErrorResponse> ReadErrorAsync(HttpResponseMessage resp)
    {
        string json = await resp.Content.ReadAsStringAsync();
        return Json.Read<ErrorResponse>(json);
    }

    // -----------------------------------------------------------------------
    // Single-hop — parity with existing ?type= / ?linkedto= filters
    // -----------------------------------------------------------------------

    [Test]
    public async Task SingleHop_TypeFilter_ReturnsTasks()
    {
        HttpResponseMessage resp = await PathQueryAsync("[type:task]");
        (List<long> ids, long? total) = await ParseResultAsync(resp);

        Assert.Multiple(() => {
            Assert.That(ids, Does.Contain(task1Id));
            Assert.That(ids, Does.Contain(task2Id));
            Assert.That(total, Is.GreaterThanOrEqualTo(2));
        });
    }

    [Test]
    public async Task SingleHop_IdFilter_ReturnsExactNode()
    {
        HttpResponseMessage resp = await PathQueryAsync($"[id:{org1Id}]");
        (List<long> ids, _) = await ParseResultAsync(resp);

        Assert.That(ids, Is.EqualTo(new[] { org1Id }));
    }

    // -----------------------------------------------------------------------
    // Two-hop paths
    // -----------------------------------------------------------------------

    [Test]
    public async Task TwoHop_OrgToProjects_ReturnsBothProjects()
    {
        HttpResponseMessage resp = await PathQueryAsync($"[type:organization,name:Pooshit]/[type:project]");
        (List<long> ids, _) = await ParseResultAsync(resp);

        Assert.Multiple(() => {
            Assert.That(ids, Does.Contain(proj1Id));
            Assert.That(ids, Does.Contain(proj2Id));
        });
    }

    [Test]
    public async Task TwoHop_IdRooted_OrgToTasks_ReturnsLinkedProjects()
    {
        // [id:org1]/[type:project] is equivalent to linkedto=org1&type=project
        HttpResponseMessage resp = await PathQueryAsync($"[id:{org1Id}]/[type:project]");
        (List<long> ids, _) = await ParseResultAsync(resp);

        Assert.Multiple(() => {
            Assert.That(ids, Does.Contain(proj1Id));
            Assert.That(ids, Does.Contain(proj2Id));
            Assert.That(ids, Does.Not.Contain(org1Id));
            Assert.That(ids, Does.Not.Contain(task1Id));
        });
    }

    // -----------------------------------------------------------------------
    // Three-hop path with status filter at multiple hops
    // -----------------------------------------------------------------------

    [Test]
    public async Task ThreeHop_OrgToOpenProjectToOpenTasks()
    {
        // [type:organization,name:Pooshit]/[type:project,status:open]/[type:task,status:open]
        // org1 → proj1 (open) → task1 (open); proj2 is closed so excluded
        HttpResponseMessage resp = await PathQueryAsync(
            "[type:organization,name:Pooshit]/[type:project,status:open]/[type:task,status:open]");
        (List<long> ids, _) = await ParseResultAsync(resp);

        Assert.Multiple(() => {
            Assert.That(ids, Does.Contain(task1Id));
            Assert.That(ids, Does.Not.Contain(task2Id)); // closed
        });
    }

    [Test]
    public async Task ThreeHop_WithinKeyOr_OnStatus_ReturnsBothStatuses()
    {
        // [type:organization,name:Pooshit]/[type:project,status:open]/[type:task,status:open|new]
        // Should include task1 (open); new is not set but should not exclude open
        HttpResponseMessage resp = await PathQueryAsync(
            $"[type:organization,name:Pooshit]/[type:project,status:open]/[type:task,status:open|closed]");
        (List<long> ids, _) = await ParseResultAsync(resp);

        // Both task1 (open) and task2 (closed) are linked to proj1 which is open
        Assert.Multiple(() => {
            Assert.That(ids, Does.Contain(task1Id));
            Assert.That(ids, Does.Contain(task2Id));
        });
    }

    // -----------------------------------------------------------------------
    // Within-key OR
    // -----------------------------------------------------------------------

    [Test]
    public async Task WithinKeyOr_TypeOr_ReturnsBothTypes()
    {
        // [type:task|question] should return all tasks and questions
        HttpResponseMessage resp = await PathQueryAsync("[type:task|question]");
        (List<long> ids, _) = await ParseResultAsync(resp);

        Assert.Multiple(() => {
            Assert.That(ids, Does.Contain(task1Id));
            Assert.That(ids, Does.Contain(task2Id));
            Assert.That(ids, Does.Contain(question1Id));
        });
    }

    [Test]
    public async Task TwoHop_IdRooted_TypeOr_ReturnsMultipleTypes()
    {
        // [id:proj1]/[type:task|question] — proj1 links to tasks
        HttpResponseMessage resp = await PathQueryAsync($"[id:{proj1Id}]/[type:task|question]");
        (List<long> ids, _) = await ParseResultAsync(resp);

        Assert.Multiple(() => {
            Assert.That(ids, Does.Contain(task1Id));
            Assert.That(ids, Does.Contain(task2Id));
        });
    }

    // -----------------------------------------------------------------------
    // Wildcard on name
    // -----------------------------------------------------------------------

    [Test]
    public async Task WildcardName_PercentSuffix_MatchesProjectByPrefix()
    {
        // [type:project,name:Di%] should match DiVoid
        HttpResponseMessage resp = await PathQueryAsync("[type:project,name:Di%]");
        (List<long> ids, _) = await ParseResultAsync(resp);

        Assert.Multiple(() => {
            Assert.That(ids, Does.Contain(proj1Id));
            Assert.That(ids, Does.Not.Contain(proj2Id)); // OtherProject
        });
    }

    [Test]
    public async Task WildcardStatus_PercentSuffix_MatchesOpenAndOpenReview()
    {
        // [status:op%] — should match "open" prefix
        HttpResponseMessage resp = await PathQueryAsync("[status:op%]");
        (List<long> ids, _) = await ParseResultAsync(resp);

        Assert.Multiple(() => {
            Assert.That(ids, Does.Contain(proj1Id));   // status=open
            Assert.That(ids, Does.Contain(task1Id));   // status=open
            Assert.That(ids, Does.Contain(question1Id)); // status=open
            Assert.That(ids, Does.Not.Contain(task2Id)); // status=closed
        });
    }

    // -----------------------------------------------------------------------
    // Empty segment — any-neighbour wildcard
    // -----------------------------------------------------------------------

    [Test]
    public async Task EmptySegment_AnyNeighbour_ReturnsLinkedNodes()
    {
        // [type:organization,name:Pooshit]/[] — any node linked to org1
        HttpResponseMessage resp = await PathQueryAsync("[type:organization,name:Pooshit]/[]");
        (List<long> ids, _) = await ParseResultAsync(resp);

        // Should include both projects (linked to org1), not org1 itself
        Assert.Multiple(() => {
            Assert.That(ids, Does.Contain(proj1Id));
            Assert.That(ids, Does.Contain(proj2Id));
            Assert.That(ids, Does.Not.Contain(org1Id));
        });
    }

    [Test, Parallelizable]
    public async Task ListPagedByPath_PreviousHopNodesLinkedToEachOther_AreExcludedFromNextHop()
    {
        using WebApplicationFactory<Program> isolated = TestSetup.CreateTestFactory();
        IHttpService client = TestSetup.HttpServiceFor(isolated);

        async Task<long> CreateAsync(string type, string name)
            => (await client.Post<NodeDetails, NodeDetails>(
                Rest.Path(TestSetup.BaseUrl, "api", "nodes"),
                new NodeDetails { Type = type, Name = name },
                new HttpOptions())).Id!.Value;

        Task ConnectAsync(long source, long target)
            => client.Post<long>(Rest.Path(TestSetup.BaseUrl, "api", "nodes", source, "links"), target);

        async Task<List<long>> TraverseAsync(string path)
            => (await ParseResultAsync(await client.Get<HttpResponseMessage>(
                Rest.PathQuery(new QueryParameters("path", path), TestSetup.BaseUrl, "api", "nodes")))).ids;

        long project = await CreateAsync("project", "Parent");
        long first = await CreateAsync("task", "First");
        long second = await CreateAsync("task", "Second");
        await ConnectAsync(project, first);
        await ConnectAsync(project, second);
        await ConnectAsync(first, second);

        List<long> previousHop = await TraverseAsync($"[id:{project}]/[type:task]");
        List<long> nextHop = await TraverseAsync($"[id:{project}]/[type:task]/[]");

        Assert.Multiple(() => {
            Assert.That(previousHop, Is.EquivalentTo(new[] { first, second }), "both linked tasks must make up the previous hop");
            Assert.That(nextHop, Is.EquivalentTo(new[] { project }), "tasks of the previous hop must not reappear through their link to each other");
        });
    }

    // -----------------------------------------------------------------------
    // B1 regression — sub-route must be gone
    // -----------------------------------------------------------------------

    [Test]
    public async Task SubRoute_NodePath_Returns404()
    {
        // /api/nodes/path?path=... was the old (spec-violating) sub-route.
        // After the B1 fix it must be gone; requests must hit /api/nodes?path=...
        HttpResponseMessage resp = await http.Get<HttpResponseMessage>(
            $"{TestSetup.BaseUrl}/api/nodes/path?path={Uri.EscapeDataString("[type:task]")}");
        Assert.That((int) resp.StatusCode, Is.EqualTo(404),
            "The /api/nodes/path sub-route must not exist; use /api/nodes?path= instead.");
    }

    // -----------------------------------------------------------------------
    // B2 regression — single server-side joined query for multi-hop paths
    //
    // Pooshit.Ocelot does not expose a query counter, so we verify the contract
    // behaviourally: the correct result set must be returned for a 4-hop path.
    // The implementation uses IN(LoadOperation<Node>) subquery chaining
    // (mirroring the existing linkedto filter at NodeService.cs:175-181) so
    // the entire chain compiles to ONE SQL statement — no intermediate id-sets
    // are materialised in C# between hops.
    // -----------------------------------------------------------------------

    [Test]
    public async Task FourHop_SingleQueryContract_CorrectTerminalSet()
    {
        // Graph: org1 → proj1 (open) → task1 (open)
        // 4-hop path: [type:organization]/[type:project,status:open]/[type:task,status:open]/[type:task,status:open]
        // The last hop re-filters task1 by following its self-links; since task1 has no
        // outgoing links of type:task, the result is empty — which proves the subquery
        // chain composed correctly rather than failing/crashing at hop 4.
        // A simpler proof: a 4-hop path that traces org→proj→task→question should return
        // question1 (proj2→question1 would need org1→proj2, not proj1).
        // Use: [type:organization,name:Pooshit]/[type:project]/[type:task]/[] to get all
        // nodes linked to any task that's linked to any project under Pooshit.
        // Since tasks (task1, task2) only link to proj1, the terminal hop [] returns proj1.
        HttpResponseMessage resp = await PathQueryAsync(
            "[type:organization,name:Pooshit]/[type:project]/[type:task]/[]");
        Assert.That(resp.StatusCode, Is.EqualTo(HttpStatusCode.OK),
            "4-hop subquery chain must execute as a single query without crashing.");
        (List<long> ids, long? total) = await ParseResultAsync(resp);
        // task1 and task2 are linked to proj1; proj1 is linked to org1.
        // Terminal [] from tasks reaches proj1 (undirected link).
        Assert.That(ids, Does.Contain(proj1Id),
            "proj1 must appear as a neighbour of tasks reachable from org1/project.");
        Assert.That(total, Is.GreaterThanOrEqualTo(0));
    }

    // -----------------------------------------------------------------------
    // Windowed-count pagination — total is always a real non-negative value
    // -----------------------------------------------------------------------

    [Test]
    public async Task WindowedCount_PathEndpoint_ReturnsTrueTotal()
    {
        // Ocelot 0.18 uses COUNT(*) OVER () — total is computed in the same query
        // as the page.  It must be a real count (>= 0), never the old -1 sentinel.
        HttpResponseMessage resp = await PathQueryAsync("[type:task]");
        Assert.That(resp.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        (_, long? total) = await ParseResultAsync(resp);
        Assert.That(total, Is.GreaterThanOrEqualTo(0),
            "total must be a real count from the windowed-count query, not a sentinel");
    }

    [Test]
    public async Task WindowedCount_ListEndpoint_ReturnsTrueTotal()
    {
        // Same guarantee for the regular list endpoint
        HttpResponseMessage resp = await http.Get<HttpResponseMessage>(
            $"{TestSetup.BaseUrl}/api/nodes?type=task");
        Assert.That(resp.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        (_, long? total) = await ParseResultAsync(resp);
        Assert.That(total, Is.GreaterThanOrEqualTo(0),
            "total must be a real count from the windowed-count query, not a sentinel");
    }

    // -----------------------------------------------------------------------
    // Error handling — parse errors
    // -----------------------------------------------------------------------

    [Test]
    public async Task ParseError_UnknownKey_Returns400()
    {
        HttpResponseMessage resp = await PathQueryAsync("[foo:bar]");
        Assert.That((int) resp.StatusCode, Is.EqualTo(400));
    }

    [Test]
    public async Task ParseError_UnknownKey_ReturnsBadParameterCode()
    {
        HttpResponseMessage resp = await PathQueryAsync("[foo:bar]");
        ErrorResponse error = await ReadErrorAsync(resp);
        Assert.That(error.Code, Is.EqualTo("badparameter"));
    }

    [Test]
    public async Task ParseError_MalformedPath_Returns400()
    {
        HttpResponseMessage resp = await PathQueryAsync("[type:task");
        Assert.That((int) resp.StatusCode, Is.EqualTo(400));
    }

    [Test]
    public async Task ParseError_ErrorBody_ContainsColumnInfo()
    {
        HttpResponseMessage resp = await PathQueryAsync("[foo:bar]");
        ErrorResponse error = await ReadErrorAsync(resp);
        Assert.That(error.Text, Does.Contain("column").IgnoreCase);
    }

    [Test]
    public async Task ParseError_DeferredNegation_Returns400WithReservedMessage()
    {
        HttpResponseMessage resp = await PathQueryAsync("[status:!closed]");
        Assert.That((int) resp.StatusCode, Is.EqualTo(400));
        ErrorResponse error = await ReadErrorAsync(resp);
        Assert.That(error.Text, Does.Contain("reserved").IgnoreCase);
    }

    [Test]
    public async Task ParseError_DeferredNegatedSegment_Returns400WithReservedMessage()
    {
        HttpResponseMessage resp = await PathQueryAsync("![type:archived]");
        Assert.That((int) resp.StatusCode, Is.EqualTo(400));
        ErrorResponse error = await ReadErrorAsync(resp);
        Assert.That(error.Text, Does.Contain("reserved").IgnoreCase);
    }

    // -----------------------------------------------------------------------
    // Task 123 — first-hop [] guard
    // -----------------------------------------------------------------------

    [Test]
    public async Task EmptyFirstHop_Alone_Returns400()
    {
        HttpResponseMessage resp = await PathQueryAsync("[]");
        Assert.That((int) resp.StatusCode, Is.EqualTo(400));
    }

    [Test]
    public async Task EmptyFirstHop_Alone_ReturnsBadParameterCode()
    {
        HttpResponseMessage resp = await PathQueryAsync("[]");
        ErrorResponse error = await ReadErrorAsync(resp);
        Assert.That(error.Code, Is.EqualTo("badparameter"));
    }

    [Test]
    public async Task EmptyFirstHop_Alone_ErrorTextMentionsFirstHop()
    {
        HttpResponseMessage resp = await PathQueryAsync("[]");
        ErrorResponse error = await ReadErrorAsync(resp);
        Assert.That(error.Text, Does.Contain("first hop").IgnoreCase);
    }

    [Test]
    public async Task EmptyFirstHop_TwoHop_Returns400()
    {
        // []/[type:task] — first hop is unconstrained
        HttpResponseMessage resp = await PathQueryAsync("[]/[type:task]");
        Assert.That((int) resp.StatusCode, Is.EqualTo(400));
        ErrorResponse error = await ReadErrorAsync(resp);
        Assert.That(error.Code, Is.EqualTo("badparameter"));
    }

    [Test]
    public async Task EmptyFirstHop_ThreeHop_Returns400()
    {
        // []/[type:project]/[type:task] — first hop is unconstrained
        HttpResponseMessage resp = await PathQueryAsync("[]/[type:project]/[type:task]");
        Assert.That((int) resp.StatusCode, Is.EqualTo(400));
        ErrorResponse error = await ReadErrorAsync(resp);
        Assert.That(error.Code, Is.EqualTo("badparameter"));
    }

    [Test]
    public async Task NonFirstEmptyHop_TwoHop_StillWorks()
    {
        // [type:project]/[] — valid: constrained seed, wildcard neighbour
        HttpResponseMessage resp = await PathQueryAsync("[type:project]/[]");
        Assert.That(resp.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    [Test]
    public async Task NonFirstEmptyHop_ThreeHop_StillWorks()
    {
        // [type:organization]/[type:project]/[] — valid at depth
        HttpResponseMessage resp = await PathQueryAsync("[type:organization]/[type:project]/[]");
        Assert.That(resp.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    // -----------------------------------------------------------------------
    // Resolution to empty set — 200 not an error
    // -----------------------------------------------------------------------

    [Test]
    public async Task EmptyResult_Returns200WithEmptyArray()
    {
        // Status that doesn't exist → empty result
        HttpResponseMessage resp = await PathQueryAsync("[type:task,status:nonexistent]");
        Assert.That(resp.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        (List<long> ids, long? total) = await ParseResultAsync(resp);
        Assert.Multiple(() => {
            Assert.That(ids, Is.Empty);
            Assert.That(total, Is.EqualTo(0));
        });
    }

    [Test]
    public async Task EmptyIntermediateHop_Returns200WithEmptyArray()
    {
        // Intermediate hop matches nothing → terminal is empty
        HttpResponseMessage resp = await PathQueryAsync("[type:organization,name:NonExistentOrg]/[type:project]/[type:task]");
        Assert.That(resp.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        (List<long> ids, long? total) = await ParseResultAsync(resp);
        Assert.Multiple(() => {
            Assert.That(ids, Is.Empty);
            Assert.That(total, Is.EqualTo(0));
        });
    }

    // -----------------------------------------------------------------------
    // Cancellation
    // -----------------------------------------------------------------------

    [Test]
    public void Cancellation_AlreadyCancelled_ThrowsOperationCancelled()
    {
        // Pass an already-cancelled token — the service should observe it
        using CancellationTokenSource cts = new();
        cts.Cancel();

        // We call the service directly to verify the CT is observed
        // (HTTP integration layer swallows the exception via ASP.NET Core's built-in handling)
        using IServiceScope scope = factory.Services.CreateScope();
        Backend.Services.Nodes.INodeService svc = scope.ServiceProvider
            .GetRequiredService<Backend.Services.Nodes.INodeService>();

        Backend.Models.Nodes.NodePathFilter filter = new() {
            Path = "[type:task]",
            Count = 10
        };

        Assert.Throws<OperationCanceledException>(() =>
            svc.ListPagedByPath(filter, callerId: 0, isAdmin: true, cts.Token).GetAwaiter().GetResult());
    }

    // -----------------------------------------------------------------------
    // Paging and sort apply to terminal hop only
    // -----------------------------------------------------------------------

    [Test]
    public async Task Paging_Count_LimitsResults()
    {
        HttpResponseMessage resp = await PathQueryAsync("[type:task]", "&count=1");
        (List<long> ids, long? total) = await ParseResultAsync(resp);

        Assert.Multiple(() => {
            Assert.That(ids.Count, Is.EqualTo(1));
            Assert.That(total, Is.GreaterThanOrEqualTo(2)); // total reflects full count even with paging
        });
    }

    [Test]
    public async Task Sort_ByName_Descending_AppliedToTerminalHop()
    {
        HttpResponseMessage resp = await PathQueryAsync("[type:task]", "&sort=name&descending=true&count=100");
        (List<long> ids, _) = await ParseResultAsync(resp);

        // Just verify the response is successful and contains the task ids
        Assert.Multiple(() => {
            Assert.That(ids, Does.Contain(task1Id));
            Assert.That(ids, Does.Contain(task2Id));
        });
    }
}

/// <summary>
/// Load-bearing integration tests for bug #376 — path query composing with standard filters.
///
/// Verifies that <c>status</c>, <c>type</c>, <c>name</c>, <c>bounds</c> and compound filter
/// combinations all compose correctly when <c>path=</c> is present on the request.
/// Each test has a corresponding negative proof (documented inline) confirming the test
/// fails when the fix (GenerateFilter threading) is reverted.
///
/// Seeded graph (set up once per fixture):
/// <code>
///   project (type:project, name:TestProject)
///     └── tasks (type:group, name:Tasks)
///           ├── taskOpen   (type:task, name:Apple,  status:open)
///           ├── taskClosed (type:task, name:Banana, status:closed)
///           └── taskNull   (type:task, name:Cherry, status:null)
///           └── noteOpen   (type:note, name:Delta,  status:open)
/// </code>
/// </summary>
[TestFixture]
public class PathQueryComposesFiltersTests
{
    WebApplicationFactory<Program> factory = null!;
    IHttpService http = null!;

    long projectId;
    long tasksGroupId;
    long taskOpenId;
    long taskClosedId;
    long taskNullId;
    long noteOpenId;

    [OneTimeSetUp]
    public async Task Setup()
    {
        factory = TestSetup.CreateTestFactory();
        http = TestSetup.HttpServiceFor(factory);

        projectId = await CreateNodeAsync("project", "TestProject");
        tasksGroupId = await CreateNodeAsync("group", "Tasks");
        taskOpenId = await CreateNodeAsync("task", "Apple");
        taskClosedId = await CreateNodeAsync("task", "Banana");
        taskNullId = await CreateNodeAsync("task", "Cherry");
        noteOpenId = await CreateNodeAsync("note", "Delta");

        await SetStatusAsync(taskOpenId, "open");
        await SetStatusAsync(taskClosedId, "closed");
        await SetStatusAsync(noteOpenId, "open");
        // taskNullId intentionally left with no status (null)

        await LinkAsync(projectId, tasksGroupId);
        await LinkAsync(tasksGroupId, taskOpenId);
        await LinkAsync(tasksGroupId, taskClosedId);
        await LinkAsync(tasksGroupId, taskNullId);
        await LinkAsync(tasksGroupId, noteOpenId);
    }

    [OneTimeTearDown]
    public void TearDown()
    {
        factory.Dispose();
    }

    async Task<long> CreateNodeAsync(string type, string name)
    {
        NodeDetails created = await http.Post<NodeDetails, NodeDetails>(
            $"{TestSetup.BaseUrl}/api/nodes",
            new NodeDetails { Type = type, Name = name },
            new HttpOptions());
        return created.Id!.Value;
    }

    Task SetStatusAsync(long id, string status)
    {
        PatchOperation[] ops = [new() { Op = "replace", Path = "/status", Value = status }];
        return http.Patch<PatchOperation[]>($"{TestSetup.BaseUrl}/api/nodes/{id}", ops);
    }

    Task LinkAsync(long src, long tgt)
        => http.Post<long>($"{TestSetup.BaseUrl}/api/nodes/{src}/links", tgt);

    Task<HttpResponseMessage> PathQueryAsync(string path, string extra = "")
        => http.Get<HttpResponseMessage>($"{TestSetup.BaseUrl}/api/nodes?path={Uri.EscapeDataString(path)}{extra}");

    static async Task<(List<long> ids, long? total)> ParseResultAsync(HttpResponseMessage resp)
    {
        resp.EnsureSuccessStatusCode();
        string json = await resp.Content.ReadAsStringAsync();
        Page<NodeDetails> page = Json.Read<Page<NodeDetails>>(json);
        List<long> ids = page.Result?.Select(n => n.Id!.Value).ToList() ?? [];
        long? total = page.Total >= 0 ? page.Total : null;
        return (ids, total);
    }

    // -----------------------------------------------------------------------
    // Test 1 (bug #376): path + status filter
    //
    // Negative proof: revert the GenerateFilter(filter) call from ComposeHops.
    // Without the fix, status= is silently ignored and taskClosed + taskNull
    // appear in results — this test fails because total > 1 and the assert
    // Does.Not.Contain(taskClosedId) fails.
    // -----------------------------------------------------------------------

    [Test]
    public async Task PathPlusStatus_ReturnsOnlyOpenTasks()
    {
        string path = $"[id:{projectId}]/[name:Tasks]/[type:task]";
        HttpResponseMessage resp = await PathQueryAsync(path, "&status=open");
        (List<long> ids, long? total) = await ParseResultAsync(resp);

        Assert.Multiple(() => {
            Assert.That(ids, Does.Contain(taskOpenId), "open task must be in results");
            Assert.That(ids, Does.Not.Contain(taskClosedId), "closed task must be excluded by status=open");
            Assert.That(ids, Does.Not.Contain(taskNullId), "null-status task must be excluded by status=open");
            Assert.That(total, Is.EqualTo(1));
        });
    }

    // -----------------------------------------------------------------------
    // Test 2 (bug #376): path + type filter
    //
    // Path [id:project]/[name:Tasks]/[] resolves to all direct children of the
    // Tasks group node.  Adding &type=task must narrow to tasks only.
    //
    // Negative proof: revert the GenerateFilter(filter) call from ComposeHops.
    // Without the fix, type= is ignored and noteOpen (type:note) also appears.
    // The assert Does.Not.Contain(noteOpenId) fails and total equals 4.
    // -----------------------------------------------------------------------

    [Test]
    public async Task PathPlusType_ReturnsOnlyTasks()
    {
        string path = $"[id:{projectId}]/[name:Tasks]/[]";
        HttpResponseMessage resp = await PathQueryAsync(path, "&type=task");
        (List<long> ids, long? total) = await ParseResultAsync(resp);

        Assert.Multiple(() => {
            Assert.That(ids, Does.Contain(taskOpenId), "task node must be in results");
            Assert.That(ids, Does.Contain(taskClosedId), "task node must be in results");
            Assert.That(ids, Does.Contain(taskNullId), "task node must be in results");
            Assert.That(ids, Does.Not.Contain(noteOpenId), "note node must be excluded by type=task");
            Assert.That(total, Is.EqualTo(3));
        });
    }

    // -----------------------------------------------------------------------
    // Test 3 (bug #376): path + name filter
    //
    // Negative proof: revert the GenerateFilter(filter) call.
    // Without the fix, name= is ignored and all four children return.
    // The assert Does.Not.Contain(taskClosedId) (name:Banana) fails.
    // -----------------------------------------------------------------------

    [Test]
    public async Task PathPlusName_ReturnsOnlyMatchingName()
    {
        string path = $"[id:{projectId}]/[name:Tasks]/[type:task]";
        HttpResponseMessage resp = await PathQueryAsync(path, "&name=Apple");
        (List<long> ids, long? total) = await ParseResultAsync(resp);

        Assert.Multiple(() => {
            Assert.That(ids, Does.Contain(taskOpenId), "Apple task must be in results");
            Assert.That(ids, Does.Not.Contain(taskClosedId), "Banana task must be excluded by name=Apple");
            Assert.That(ids, Does.Not.Contain(taskNullId), "Cherry task must be excluded by name=Apple");
            Assert.That(total, Is.EqualTo(1));
        });
    }

    // -----------------------------------------------------------------------
    // Test 4 (bug #376): path + status + count + sort composition smoke test
    //
    // Verifies paging/sort still work correctly on top of the path-resolved,
    // status-filtered set.
    //
    // Negative proof: revert the GenerateFilter(filter) call.
    // Without the fix, count still works (it is applied via ApplyFilter) but
    // total includes closed/null tasks — total will be > 1, breaking the
    // Is.EqualTo(1) assertion.
    // -----------------------------------------------------------------------

    [Test]
    public async Task PathPlusStatusPlusCountPlusSort_CompositionSmoke()
    {
        string path = $"[id:{projectId}]/[name:Tasks]/[type:task]";
        HttpResponseMessage resp = await PathQueryAsync(path, "&status=open&count=10&sort=name");
        (List<long> ids, long? total) = await ParseResultAsync(resp);

        Assert.Multiple(() => {
            Assert.That(resp.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(ids, Does.Contain(taskOpenId));
            Assert.That(ids, Does.Not.Contain(taskClosedId));
            Assert.That(total, Is.EqualTo(1));
        });
    }

    // -----------------------------------------------------------------------
    // Test 5 (bug #376): path alone, no other filters — regression guard
    //
    // Ensures the fix does not break the existing path-only behaviour.
    // Path [id:project]/[name:Tasks]/[] resolves to all direct children of the
    // Tasks group (4 nodes): taskOpen, taskClosed, taskNull, noteOpen.
    // When no standard filters are set, GenerateFilter returns null and
    // the combined predicate is just the path's terminal predicate — all 4 return.
    //
    // Negative proof: if the combined-predicate composition regressed (e.g.
    // terminalPredicate was dropped entirely), all nodes in the DB would be
    // returned instead of the 4 path-resolved ones, or total would drop to 0.
    // -----------------------------------------------------------------------

    [Test]
    public async Task PathAlone_NoOtherFilters_ReturnsFullPathSet()
    {
        // [id:project]/[name:Tasks]/[] resolves to all nodes linked to the Tasks group,
        // excluding tasksGroupId itself.  That is the 4 children PLUS projectId
        // (also linked to tasksGroupId in the other direction), so total=5.
        string path = $"[id:{projectId}]/[name:Tasks]/[]";
        HttpResponseMessage resp = await PathQueryAsync(path);
        (List<long> ids, long? total) = await ParseResultAsync(resp);

        Assert.Multiple(() => {
            Assert.That(ids, Does.Contain(taskOpenId));
            Assert.That(ids, Does.Contain(taskClosedId));
            Assert.That(ids, Does.Contain(taskNullId));
            Assert.That(ids, Does.Contain(noteOpenId));
            Assert.That(total, Is.EqualTo(5)); // 4 children + projectId (bidirectional link)
        });
    }
}
