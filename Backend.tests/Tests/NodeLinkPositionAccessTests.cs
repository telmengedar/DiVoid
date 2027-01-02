using Backend.Models.Messages;
using Backend.Models.Nodes;
using Backend.tests.Fixtures;
using Pooshit.Json;
using Pooshit.Ocelot.Entities;
using static Backend.tests.Fixtures.OrganizationTestEnvironment;

namespace Backend.tests.Tests;

/// <summary>Checks that link operations write only nodes the caller may write.</summary>
[TestFixture, Parallelizable]
public class NodeLinkPositionAccessTests {
    static async Task<long> Create(OrganizationTestEnvironment environment, long user, NodeAccess access, double position = 0, params long[] links) =>
        (await environment.Graph.Nodes.CreateNode(new NodeDetails { Name = "node", Access = access, X = position, Y = position, Links = links }, user)).Id!.Value;

    static Task<NodeDetails> Read(OrganizationTestEnvironment environment, long nodeId) =>
        environment.Graph.Nodes.GetNodeById(nodeId, environment.Graph.OwnerId, false);

    static Task<long> Edges(OrganizationTestEnvironment environment, long source, long target) =>
        environment.Database.Load<NodeLink>(Pooshit.Ocelot.Tokens.DB.Count()).Where(l => l.SourceId == source && l.TargetId == target).ExecuteScalarAsync<long>();

    static async Task<string> OwnerNotice(OrganizationTestEnvironment environment) {
        long owner = environment.Graph.OwnerId;
        return (await environment.Database.Load<Message>().Where(m => m.RecipientId == owner).ExecuteEntityAsync()).Body;
    }

    static Task Watch(OrganizationTestEnvironment environment, long nodeId) =>
        environment.Graph.Nodes.RegisterHook(new NodeHook { NodeId = nodeId, UserId = environment.Graph.OwnerId, Tag = "route" }, environment.Graph.OwnerId, false);

    /// <summary>Checks a target the caller may only read is linked but not written.</summary>
    /// <param name="postgres">Whether PostgreSQL is selected.</param>
    /// <param name="access">The access of the target.</param>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task LinkNodes_TargetReadOnlyForCaller_LeavesTargetUnchanged([Values] bool postgres, [Values(NodeAccess.Read, NodeAccess.OrgRead)] NodeAccess access) {
        using OrganizationTestEnvironment environment = await OrganizationTestEnvironment.Create(postgres);
        long caller = await environment.User(environment.OrganizationId);
        long source = await Create(environment, caller, NodeAccess.Read, 100);
        long target = await Create(environment, environment.Graph.OwnerId, access);
        await Watch(environment, target);
        string before = Json.WriteString(await Read(environment, target));

        await environment.Graph.Nodes.LinkNodes(source, target, caller, false);

        Assert.That(await Edges(environment, source, target), Is.EqualTo(1));
        Assert.That(Json.WriteString(await Read(environment, target)), Is.EqualTo(before));
        Assert.That(await OwnerNotice(environment), Does.Contain("Link added").And.Not.Contain("Position changed"));
    }

    /// <summary>Checks a target the caller may write is still positioned next to the source.</summary>
    /// <param name="postgres">Whether PostgreSQL is selected.</param>
    /// <param name="access">The access of the target.</param>
    /// <param name="admin">Whether the caller is an administrator.</param>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    [TestCase(false, NodeAccess.Read | NodeAccess.Write, false), TestCase(true, NodeAccess.Read | NodeAccess.Write, false)]
    [TestCase(false, NodeAccess.OrgRead | NodeAccess.OrgWrite, false), TestCase(true, NodeAccess.OrgRead | NodeAccess.OrgWrite, false)]
    [TestCase(false, NodeAccess.None, true), TestCase(true, NodeAccess.None, true)]
    public async Task LinkNodes_TargetWritableByCaller_PositionsTarget(bool postgres, NodeAccess access, bool admin) {
        using OrganizationTestEnvironment environment = await OrganizationTestEnvironment.Create(postgres);
        long caller = await environment.User(environment.OrganizationId);
        long source = await Create(environment, caller, NodeAccess.Read, 100);
        long target = await Create(environment, environment.Graph.OwnerId, access);
        await Watch(environment, target);

        await environment.Graph.Nodes.LinkNodes(source, target, caller, admin);

        NodeDetails moved = await Read(environment, target);
        Assert.That(Math.Sqrt(Math.Pow(moved.X!.Value - 100, 2) + Math.Pow(moved.Y!.Value - 100, 2)), Is.EqualTo(200).Within(1e-9));
        Assert.That(await OwnerNotice(environment), Does.Contain("Link added").And.Contain("Position changed"));
    }

    /// <summary>Checks linking moves no writable node which is not an endpoint of the link.</summary>
    /// <param name="postgres">Whether PostgreSQL is selected.</param>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task LinkNodes_TargetWritableByCaller_LeavesOtherNodesUnchanged([Values] bool postgres) {
        using OrganizationTestEnvironment environment = await OrganizationTestEnvironment.Create(postgres);
        long caller = await environment.User(environment.OrganizationId);
        long source = await Create(environment, caller, NodeAccess.Read, 100);
        long target = await Create(environment, caller, NodeAccess.Read);
        long other = await Create(environment, caller, NodeAccess.Read);
        string before = Json.WriteString(await Read(environment, other));

        await environment.Graph.Nodes.LinkNodes(source, target, caller, false);

        Assert.That((await Read(environment, target)).X, Is.Not.Zero);
        Assert.That(Json.WriteString(await Read(environment, other)), Is.EqualTo(before));
    }

    /// <summary>Checks patching a link writes neither the position nor other properties of a read-only target.</summary>
    /// <param name="postgres">Whether PostgreSQL is selected.</param>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task PatchLink_TargetReadOnlyForCaller_LeavesTargetUnchanged([Values] bool postgres) {
        using OrganizationTestEnvironment environment = await OrganizationTestEnvironment.Create(postgres);
        long caller = await environment.User(environment.OrganizationId);
        long source = await Create(environment, caller, NodeAccess.Read, 100);
        long target = await Create(environment, environment.Graph.OwnerId, NodeAccess.Read);
        await environment.Graph.Nodes.LinkNodes(source, target, caller, false);
        string before = Json.WriteString(await Read(environment, target));

        NodeLink patched = await environment.Graph.Nodes.PatchLink(source, target, [Patch("/context", "changed")], caller, false, default);

        Assert.That(patched.Context, Is.EqualTo("changed"));
        Assert.That(Json.WriteString(await Read(environment, target)), Is.EqualTo(before));
    }

    /// <summary>Checks unlinking writes neither the position nor other properties of a read-only target.</summary>
    /// <param name="postgres">Whether PostgreSQL is selected.</param>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task UnlinkNodes_TargetReadOnlyForCaller_LeavesTargetUnchanged([Values] bool postgres) {
        using OrganizationTestEnvironment environment = await OrganizationTestEnvironment.Create(postgres);
        long caller = await environment.User(environment.OrganizationId);
        long source = await Create(environment, caller, NodeAccess.Read, 100);
        long target = await Create(environment, environment.Graph.OwnerId, NodeAccess.Read);
        await environment.Graph.Nodes.LinkNodes(source, target, caller, false);
        string before = Json.WriteString(await Read(environment, target));

        await environment.Graph.Nodes.UnlinkNodes(source, target, caller, false);

        Assert.That(await Edges(environment, source, target), Is.Zero);
        Assert.That(Json.WriteString(await Read(environment, target)), Is.EqualTo(before));
    }

    /// <summary>Checks creating a node with a link writes nothing on a read-only target.</summary>
    /// <param name="postgres">Whether PostgreSQL is selected.</param>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task CreateNode_LinkTargetReadOnlyForCaller_LeavesTargetUnchanged([Values] bool postgres) {
        using OrganizationTestEnvironment environment = await OrganizationTestEnvironment.Create(postgres);
        long caller = await environment.User(environment.OrganizationId);
        long target = await Create(environment, environment.Graph.OwnerId, NodeAccess.Read);
        string before = Json.WriteString(await Read(environment, target));

        long created = await Create(environment, caller, NodeAccess.Read, 100, target);

        Assert.That(await Edges(environment, created, target), Is.EqualTo(1));
        Assert.That(Json.WriteString(await Read(environment, target)), Is.EqualTo(before));
    }
}
