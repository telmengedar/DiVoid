using System.Net;
using Backend.Init;
using Backend.Models.Messages;
using Backend.Models.Nodes;
using Backend.Models.Users;
using Backend.Services.Transactions;
using Backend.Services.Users;
using Backend.tests.Fixtures;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using Pooshit.AspNetCore.Services.Patches;
using Pooshit.Http;
using Pooshit.Json;
using Pooshit.Ocelot.Entities;
using static Backend.tests.Fixtures.OrganizationTestEnvironment;

namespace Backend.tests.Tests;

/// <summary>Checks which home node a user may claim.</summary>
[TestFixture, Parallelizable]
public class HomeNodeClaimHttpTests {
    static async Task<long> NodeAsync(NodeChangeFeedFixture graph, long owner) =>
        (await graph.Nodes.CreateNode(new NodeDetails { Name = "home", Access = NodeAccess.Read }, owner)).Id!.Value;

    static async Task<HttpOptions> OptionsAsync(NodeChangeFeedFixture graph, long user, params string[] permissions) =>
        graph.Options(await graph.AddKeyAsync(user, permissions.Length == 0 ? ["read", "write"] : permissions));

    static Task<HttpResponseMessage> PatchMeAsync(NodeChangeFeedFixture graph, HttpOptions options, object? node, string op = "replace") =>
        SendPatchesAsync(graph, options, [new PatchOperation { Op = op, Path = "/homeNodeId", Value = node }]);

    static Task<HttpResponseMessage> SendPatchesAsync(NodeChangeFeedFixture graph, HttpOptions options, PatchOperation[] patches) =>
        graph.HttpService().Patch<PatchOperation[], HttpResponseMessage>(Url("users", "me"), patches, options);

    static async Task<long?> HomeAsync(NodeChangeFeedFixture graph, long user) =>
        (await graph.Users.GetUserById(user)).HomeNodeId;

    static Task InsertHomeAsync(NodeChangeFeedFixture graph, long user, long node) =>
        graph.Database.Update<User>().Set(u => u.HomeNodeId == node).Where(u => u.Id == user).ExecuteAsync();

    /// <summary>Checks a second user cannot take a held home node and receive its mail.</summary>
    /// <param name="postgres">Whether PostgreSQL is selected.</param>
    /// <returns>The asynchronous operation.</returns>
    [TestCase(false), TestCase(true), Parallelizable]
    public async Task PatchMe_HomeNodeOfAnotherUser_MailToThatNodeStillReachesItsHolder(bool postgres) {
        using NodeChangeFeedFixture graph = await NodeChangeFeedFixture.CreateAsync(postgres);
        long claimant = await graph.AddUserAsync();
        long holder = await graph.AddUserAsync();
        long node = await NodeAsync(graph, claimant);
        await InsertHomeAsync(graph, holder, node);

        using HttpResponseMessage taken = await PatchMeAsync(graph, await OptionsAsync(graph, claimant), node);
        using HttpResponseMessage lookup = await graph.HttpService().Get<HttpResponseMessage>(Url("nodes", node.ToString(), "user"), graph.Options());
        long recipient = Json.Read<UserIdResponse>(await lookup.Content.ReadAsStringAsync()).UserId;
        using HttpResponseMessage sent = await graph.HttpService().Post<MessageDetails, HttpResponseMessage>(Url("messages"),
            new MessageDetails { RecipientId = recipient, Subject = "to the holder", Body = "body" }, graph.Options());

        Assert.That(sent.IsSuccessStatusCode, Is.True);
        Assert.That(Json.Read<MessageDetails>(await sent.Content.ReadAsStringAsync()).RecipientId, Is.EqualTo(holder));
        Assert.That(taken.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(await HomeAsync(graph, claimant), Is.Null);
    }

    /// <summary>Checks a holder may set its node again and a released node may be claimed.</summary>
    /// <returns>The asynchronous operation.</returns>
    [Test, Parallelizable]
    public async Task PatchMe_OwnOrReleasedNode_IsAccepted() {
        using NodeChangeFeedFixture graph = await NodeChangeFeedFixture.CreateAsync();
        long first = await graph.AddUserAsync();
        long second = await graph.AddUserAsync();
        long node = await NodeAsync(graph, first);
        HttpOptions firstOptions = await OptionsAsync(graph, first);

        using HttpResponseMessage claimed = await PatchMeAsync(graph, firstOptions, node);
        using HttpResponseMessage repeated = await PatchMeAsync(graph, firstOptions, node);
        Assert.That(claimed.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(repeated.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        using HttpResponseMessage released = await PatchMeAsync(graph, firstOptions, null);
        await graph.Database.Update<Node>().Set(n => n.OwnerId == second).Where(n => n.Id == node).ExecuteAsync();
        using HttpResponseMessage taken = await PatchMeAsync(graph, await OptionsAsync(graph, second), node);
        Assert.That(released.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(taken.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await HomeAsync(graph, first), Is.Null);
        Assert.That(await HomeAsync(graph, second), Is.EqualTo(node));
    }

    /// <summary>Checks no operation can compute a home node past the claim check.</summary>
    /// <param name="op">The patch operation.</param>
    /// <param name="value">The operand.</param>
    /// <returns>The asynchronous operation.</returns>
    [TestCase("add", 1), TestCase("remove", 1), TestCase("flag", 2), TestCase("unflag", 4), Parallelizable]
    public async Task PatchMe_ArithmeticOperationOnHomeNode_IsRejected(string op, int value) {
        using NodeChangeFeedFixture graph = await NodeChangeFeedFixture.CreateAsync();
        long user = await graph.AddUserAsync();
        await InsertHomeAsync(graph, user, 101);

        using HttpResponseMessage response = await PatchMeAsync(graph, await OptionsAsync(graph, user), value, op);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(await HomeAsync(graph, user), Is.EqualTo(101));
    }

    /// <summary>Checks the administrator route refuses a held home node.</summary>
    /// <returns>The asynchronous operation.</returns>
    [Test, Parallelizable]
    public async Task PatchUser_HomeNodeOfAnotherUser_IsRejectedForAdministrators() {
        using NodeChangeFeedFixture graph = await NodeChangeFeedFixture.CreateAsync();
        long holder = await graph.AddUserAsync();
        long target = await graph.AddUserAsync();
        long node = await NodeAsync(graph, target);
        await InsertHomeAsync(graph, holder, node);
        HttpOptions admin = await OptionsAsync(graph, graph.OwnerId, "admin", "read", "write");

        using HttpResponseMessage response = await graph.HttpService().Patch<PatchOperation[], HttpResponseMessage>(
            Url("users", target.ToString()), [Patch("/homeNodeId", node)], admin);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(await HomeAsync(graph, target), Is.Null);
    }

    /// <summary>Checks every path spelling the patch applies is refused for a held node.</summary>
    /// <param name="path">The spelling of the home node path.</param>
    /// <returns>The asynchronous operation.</returns>
    [TestCase("/HOMENODEID"), TestCase("/homenodeid"), TestCase("/HomeNodeId"), Parallelizable]
    public async Task PatchMe_OtherPathSpellingOfHeldNode_IsRejected(string path) {
        using NodeChangeFeedFixture graph = await NodeChangeFeedFixture.CreateAsync();
        long claimant = await graph.AddUserAsync();
        long holder = await graph.AddUserAsync();
        long node = await NodeAsync(graph, claimant);
        long free = await NodeAsync(graph, claimant);
        await InsertHomeAsync(graph, holder, node);
        HttpOptions options = await OptionsAsync(graph, claimant);

        using HttpResponseMessage applied = await SendPatchesAsync(graph, options, [Patch(path, free)]);
        Assert.That(applied.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await HomeAsync(graph, claimant), Is.EqualTo(free));
        using HttpResponseMessage taken = await SendPatchesAsync(graph, options, [Patch(path, node)]);

        Assert.That(taken.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(await HomeAsync(graph, claimant), Is.EqualTo(free));
    }

    /// <summary>Checks a held node is refused wherever it stands among the operations of one request.</summary>
    /// <param name="values">The home nodes requested in order.</param>
    /// <returns>The asynchronous operation.</returns>
    [TestCase("held", "free"), TestCase("free", "held"), TestCase("held", "null"), TestCase("null", "held"), TestCase("free", "held", "free"), Parallelizable]
    public async Task PatchMe_HeldNodeAmongSeveralOperations_IsRejected(params string[] values) {
        using NodeChangeFeedFixture graph = await NodeChangeFeedFixture.CreateAsync();
        long claimant = await graph.AddUserAsync();
        long holder = await graph.AddUserAsync();
        long node = await NodeAsync(graph, claimant);
        long free = await NodeAsync(graph, claimant);
        await InsertHomeAsync(graph, holder, node);
        PatchOperation[] patches = values.Select(v => Patch("/homeNodeId", v switch { "held" => node, "free" => free, _ => null })).ToArray();

        using HttpResponseMessage response = await SendPatchesAsync(graph, await OptionsAsync(graph, claimant), patches);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(await HomeAsync(graph, claimant), Is.Null);
    }

    /// <summary>Checks a user cannot claim an unclaimed node of somebody else ahead of its owner.</summary>
    /// <param name="postgres">Whether PostgreSQL is selected.</param>
    /// <returns>The asynchronous operation.</returns>
    [TestCase(false), TestCase(true), Parallelizable]
    public async Task PatchMe_UnclaimedNodeOfAnotherUser_IsRejectedAndStaysFreeForItsOwner(bool postgres) {
        using NodeChangeFeedFixture graph = await NodeChangeFeedFixture.CreateAsync(postgres);
        long claimant = await graph.AddUserAsync();
        long owner = await graph.AddUserAsync();
        long node = (await graph.Nodes.CreateNode(new NodeDetails { Name = "home", Access = NodeAccess.Read | NodeAccess.Write }, owner)).Id!.Value;

        using HttpResponseMessage taken = await PatchMeAsync(graph, await OptionsAsync(graph, claimant), node);
        using HttpResponseMessage lookup = await graph.HttpService().Get<HttpResponseMessage>(Url("nodes", node.ToString(), "user"), graph.Options());
        using HttpResponseMessage claimed = await PatchMeAsync(graph, await OptionsAsync(graph, owner), node);

        Assert.That(taken.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(lookup.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(claimed.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await HomeAsync(graph, claimant), Is.Null);
        Assert.That(await HomeAsync(graph, owner), Is.EqualTo(node));
    }

    /// <summary>Checks an id no node has yet cannot be claimed in advance.</summary>
    /// <returns>The asynchronous operation.</returns>
    [Test, Parallelizable]
    public async Task PatchMe_NodeWhichDoesNotExist_IsRejected() {
        using NodeChangeFeedFixture graph = await NodeChangeFeedFixture.CreateAsync();
        long claimant = await graph.AddUserAsync();
        long next = await NodeAsync(graph, claimant) + 1;

        using HttpResponseMessage response = await PatchMeAsync(graph, await OptionsAsync(graph, claimant), next);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(await HomeAsync(graph, claimant), Is.Null);
    }

    /// <summary>Checks a stored home node the user does not own stays until the user clears it.</summary>
    /// <returns>The asynchronous operation.</returns>
    [Test, Parallelizable]
    public async Task PatchMe_StoredNodeOfAnotherUser_IsKeptUntilCleared() {
        using NodeChangeFeedFixture graph = await NodeChangeFeedFixture.CreateAsync();
        long user = await graph.AddUserAsync();
        long node = await NodeAsync(graph, graph.OwnerId);
        await InsertHomeAsync(graph, user, node);
        HttpOptions options = await OptionsAsync(graph, user);

        using HttpResponseMessage rejected = await PatchMeAsync(graph, options, node);
        Assert.That(rejected.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(await HomeAsync(graph, user), Is.EqualTo(node));
        using HttpResponseMessage cleared = await PatchMeAsync(graph, options, null);

        Assert.That(cleared.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await HomeAsync(graph, user), Is.Null);
    }

    /// <summary>Checks an administrator may set a home node the user does not own, on either route.</summary>
    /// <param name="own">Whether the administrator claims for themselves.</param>
    /// <param name="exists">Whether the claimed node exists.</param>
    /// <returns>The asynchronous operation.</returns>
    [TestCase(true, true), TestCase(true, false), TestCase(false, true), TestCase(false, false), Parallelizable]
    public async Task UpdateUser_AdministratorSetsNodeNotOwned_IsAccepted(bool own, bool exists) {
        using NodeChangeFeedFixture graph = await NodeChangeFeedFixture.CreateAsync();
        long target = own ? graph.OwnerId : await graph.AddUserAsync();
        long node = await NodeAsync(graph, await graph.AddUserAsync());
        long claimed = exists ? node : node + 1;
        HttpOptions admin = await OptionsAsync(graph, graph.OwnerId, "admin", "read", "write");

        using HttpResponseMessage response = await graph.HttpService().Patch<PatchOperation[], HttpResponseMessage>(
            Url("users", own ? "me" : target.ToString()), [Patch("/homeNodeId", claimed)], admin);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await HomeAsync(graph, target), Is.EqualTo(claimed));
    }

    /// <summary>Checks a disabled user still holds its home node.</summary>
    /// <returns>The asynchronous operation.</returns>
    [Test, Parallelizable]
    public async Task PatchMe_HomeNodeOfDisabledUser_IsRejected() {
        using NodeChangeFeedFixture graph = await NodeChangeFeedFixture.CreateAsync();
        long claimant = await graph.AddUserAsync();
        long holder = await graph.AddUserAsync();
        long node = await NodeAsync(graph, claimant);
        await InsertHomeAsync(graph, holder, node);
        await graph.Database.Update<User>().Set(u => u.Enabled == false).Where(u => u.Id == holder).ExecuteAsync();
        Assert.That(await graph.Users.IsEnabled(holder), Is.False);

        using HttpResponseMessage response = await PatchMeAsync(graph, await OptionsAsync(graph, claimant), node);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(await HomeAsync(graph, claimant), Is.Null);
    }

    /// <summary>Checks a pair sharing a node before the rule survives startup and can be separated.</summary>
    /// <param name="postgres">Whether PostgreSQL is selected.</param>
    /// <returns>The asynchronous operation.</returns>
    [TestCase(false), TestCase(true), Parallelizable]
    public async Task PatchMe_AlreadySharedHomeNode_IsKeptUntilOneUserMovesAway(bool postgres) {
        using NodeChangeFeedFixture graph = await NodeChangeFeedFixture.CreateAsync(postgres);
        long first = await graph.AddUserAsync();
        long second = await graph.AddUserAsync();
        long node = await NodeAsync(graph, first);
        long other = await NodeAsync(graph, second);
        await InsertHomeAsync(graph, first, node);
        await InsertHomeAsync(graph, second, node);
        HttpOptions firstOptions = await OptionsAsync(graph, first);
        HttpOptions secondOptions = await OptionsAsync(graph, second);

        await new DatabaseModelService(graph.Database, NullLogger<DatabaseModelService>.Instance, [], new ConfigurationBuilder().Build()).StartAsync(CancellationToken.None);
        Assert.That(await HomeAsync(graph, first), Is.EqualTo(node));
        Assert.That(await HomeAsync(graph, second), Is.EqualTo(node));

        using HttpResponseMessage repeated = await PatchMeAsync(graph, firstOptions, node);
        using HttpResponseMessage moved = await PatchMeAsync(graph, secondOptions, other);
        using HttpResponseMessage kept = await PatchMeAsync(graph, firstOptions, node);
        using HttpResponseMessage lookup = await graph.HttpService().Get<HttpResponseMessage>(Url("nodes", node.ToString(), "user"), graph.Options());

        Assert.That(repeated.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(moved.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(kept.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(Json.Read<UserIdResponse>(await lookup.Content.ReadAsStringAsync()).UserId, Is.EqualTo(first));
    }

    /// <summary>Checks two PostgreSQL claims of one free node cannot both commit.</summary>
    /// <returns>The asynchronous operation.</returns>
    [Test, Parallelizable]
    public async Task UpdateUser_ConcurrentClaimsOfOneNode_OnlyTheFirstSucceeds() {
        using NodeChangeFeedFixture graph = await NodeChangeFeedFixture.CreateAsync(true);
        long first = await graph.AddUserAsync();
        long second = await graph.AddUserAsync();
        long node = await NodeAsync(graph, first);
        IEntityManager heldDatabase = new EntityManager(OrganizationReferenceBarrier.Wrap(graph.Database.DBClient, out OrganizationReferenceBarrier barrier, "UPDATE divoid_user"));
        UserService heldUsers = new(heldDatabase, new UnitOfWorkRunner(heldDatabase, graph.Hub, []));

        Task<UserDetails> heldClaim = heldUsers.UpdateUser(first, Patch("/homeNodeId", node));
        await barrier.Locked.WaitAsync(TimeSpan.FromSeconds(5));
        Task<UserDetails> competingClaim = graph.Users.UpdateUser(second, Patch("/homeNodeId", node));
        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(10));
        while (!competingClaim.IsCompleted && graph.PostgresScalar<long>(
                   "SELECT count(*) FROM pg_locks WHERE locktype = 'advisory' AND NOT granted AND database = (SELECT oid FROM pg_database WHERE datname = current_database())") == 0)
            await Task.Delay(20, limit.Token);
        barrier.Release();

        await heldClaim.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.ThrowsAsync<ArgumentException>(() => competingClaim.WaitAsync(TimeSpan.FromSeconds(15)));
        Assert.That(await HomeAsync(graph, first), Is.EqualTo(node));
        Assert.That(await HomeAsync(graph, second), Is.Null);
    }
}
