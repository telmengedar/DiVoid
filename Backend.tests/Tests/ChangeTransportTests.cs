using System.Net;
using Backend.Errors.Exceptions;
using Backend.Models.Auth;
using Backend.Models.Messages;
using Backend.Models.Nodes;
using Backend.Services.Auth;
using Backend.Services.Messages;
using Backend.Services.NodeChanges;
using Backend.Services.Nodes;
using Backend.tests.Fixtures;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Pooshit.AspNetCore.Services.Patches;
using Pooshit.Http;
using Pooshit.Http.Paths;

namespace Backend.tests.Tests;

/// <summary>Exercises the one change transport behind the node and inbox streams.</summary>
[TestFixture, Parallelizable]
public class ChangeTransportTests {
    const string Invalidate = "event:invalidate\ndata:{}";

    /// <summary>Checks a write in another process on the same PostgreSQL database reaches the streams of this one.</summary>
    /// <param name="write">The write the other process commits.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase("node"), TestCase("message"), TestCase("message-delete"), TestCase("authority"), TestCase("cli"), Parallelizable]
    public async Task ChangeTransport_TwoHostsOnePostgres_WriteOnOneWakesOther(string write) {
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync(postgres: true);
        long member = await fixture.MemberAsync();
        MessageDetails existing = await Send(fixture.Host, fixture.OwnerId);
        using JwtAuthFixture other = new(fixture.Database);
        await using NodeChangeFeedConnection nodes = await OpenNodes(fixture);
        await using NodeChangeFeedConnection inbox = await OpenInbox(fixture);
        switch (write) {
            case "node":
                await other.Services.GetRequiredService<INodeService>().Patch(member, [Patch("/status", "elsewhere")], fixture.OwnerId, false, default);
                Assert.That(await nodes.Frame(), Is.EqualTo(Invalidate));
                break;
            case "message":
                await Send(other, fixture.OwnerId);
                Assert.That(await inbox.Frame(), Is.EqualTo(Invalidate));
                break;
            case "message-delete":
                await other.Services.GetRequiredService<MessageService>().Delete(fixture.OwnerId, false, existing.Id);
                Assert.That(await inbox.Frame(), Is.EqualTo(Invalidate));
                break;
            case "authority":
                await other.Services.GetRequiredService<IApiKeyService>().UpdateApiKey(fixture.Key.Id, Patch("/enabled", false));
                Assert.That(await nodes.Frame(), Is.EqualTo("<eof>"));
                Assert.That(await inbox.Frame(), Is.EqualTo("<eof>"));
                break;
            case "cli":
                await fixture.Database.Update<Node>().Set(node => node.X == 0d, node => node.Y == 0d).Where(node => node.Id == member).ExecuteAsync();
                NpgsqlConnectionStringBuilder target = new(fixture.PostgresConnection);
                CliResult result = await CliProcess.RunAsync(["layout-nodes"], environment => {
                    environment["Database__Type"] = "Postgres";
                    environment["Database__Host"] = target.Host;
                    environment["Database__Port"] = target.Port.ToString();
                    environment["Database__Instance"] = target.Database;
                    environment["Database__User"] = target.Username;
                    environment["Database__Password"] = target.Password;
                });
                Assert.That(result.ExitCode, Is.Zero, result.StdErr);
                Assert.That(await nodes.Frame(), Is.EqualTo(Invalidate));
                break;
        }
    }

    /// <summary>Checks an authority change made through the services closes both idle streams of the principal.</summary>
    /// <param name="postgres">Whether PostgreSQL is selected.</param>
    /// <param name="change">The authority change.</param>
    /// <returns>The asynchronous check.</returns>
    [Test, Combinatorial, Parallelizable]
    public async Task AuthorityChange_ThroughServices_ClosesIdleStreams([Values] bool postgres,
        [Values("key-disable", "key-delete", "key-owner", "key-permissions", "key-expiry", "user-disable", "user-delete", "user-permissions")] string change) {
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync(postgres);
        await using NodeChangeFeedConnection nodes = await OpenNodes(fixture);
        await using NodeChangeFeedConnection inbox = await OpenInbox(fixture);
        switch (change) {
            case "key-disable": await fixture.Keys.UpdateApiKey(fixture.Key.Id, Patch("/enabled", false)); break;
            case "key-delete": await fixture.Keys.DeleteApiKey(fixture.Key.Id); break;
            case "key-owner": await fixture.Keys.UpdateApiKey(fixture.Key.Id, Patch("/userId", await fixture.AddUserAsync())); break;
            case "key-permissions": await fixture.Keys.UpdateApiKey(fixture.Key.Id, Patch("/permissions", Array.Empty<string>())); break;
            case "key-expiry": await fixture.Keys.UpdateApiKey(fixture.Key.Id, Patch("/expiresAt", DateTime.UtcNow.AddHours(1))); break;
            case "user-disable": await fixture.Users.UpdateUser(fixture.OwnerId, Patch("/enabled", false)); break;
            case "user-delete": await fixture.Users.DeleteUser(fixture.OwnerId); break;
            case "user-permissions": await fixture.Users.UpdateUser(fixture.OwnerId, Patch("/permissions", new[] { "admin" })); break;
        }
        Assert.That(await nodes.Frame(), Is.EqualTo("<eof>"));
        Assert.That(await inbox.Frame(), Is.EqualTo("<eof>"));
    }

    /// <summary>Checks all streams of a process share one listening database session.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task ChangeTransport_OneListenerSessionPerProcess() {
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync(postgres: true);
        ApiKeyDetails second = await fixture.AddKeyAsync(fixture.OwnerId, ["read"]);
        await using NodeChangeFeedConnection nodes = await OpenNodes(fixture);
        await using NodeChangeFeedConnection inbox = await OpenInbox(fixture);
        await using NodeChangeFeedConnection another = await OpenInbox(fixture, second);
        Assert.That(fixture.PostgresScalar<long>("SELECT count(*) FROM pg_stat_activity WHERE datname=current_database() AND application_name='divoid-change-listener'"), Is.EqualTo(1));
        await Send(fixture.Host, fixture.OwnerId);
        Assert.That(await inbox.Frame(), Is.EqualTo(Invalidate));
        Assert.That(await another.Frame(), Is.EqualTo(Invalidate));
    }

    /// <summary>Checks a lost listener ends every stream, refuses new ones and serves again after its reconnect.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task ChangeTransport_ListenerLoss_ResetsAndRefusesUntilReconnected() {
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync(postgres: true);
        await using NodeChangeFeedConnection nodes = await OpenNodes(fixture);
        await using NodeChangeFeedConnection inbox = await OpenInbox(fixture);
        await AllowConnections(fixture, false);
        try {
            await ExecuteAdmin($"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname='{Database(fixture)}' AND application_name='divoid-change-listener'");
            Assert.That(await nodes.Frame(), Is.EqualTo("<eof>"));
            Assert.That(await inbox.Frame(), Is.EqualTo("<eof>"));
            using HttpResponseMessage refusedNodes = await fixture.HttpService().Get<HttpResponseMessage>(NodesPath(fixture), fixture.Options());
            Assert.That(refusedNodes.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
            Assert.That(await refusedNodes.Content.ReadAsStringAsync(), Does.Contain("graph_change_unavailable"));
            using HttpResponseMessage refusedInbox = await fixture.HttpService().Get<HttpResponseMessage>(InboxPath(), fixture.Options());
            Assert.That(refusedInbox.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
            Assert.That(await refusedInbox.Content.ReadAsStringAsync(), Does.Contain("inbox_changes_unavailable"));
        } finally {
            await AllowConnections(fixture, true);
        }
        await Reconnected(fixture);
        await using NodeChangeFeedConnection freshInbox = await OpenInbox(fixture);
        await using NodeChangeFeedConnection freshNodes = await OpenNodes(fixture);
        await Send(fixture.Host, fixture.OwnerId);
        await fixture.MemberAsync();
        Assert.That(await freshInbox.Frame(), Is.EqualTo(Invalidate));
        Assert.That(await freshNodes.Frame(), Is.EqualTo(Invalidate));
    }

    /// <summary>Checks a change set larger than one notification reaches the selectors of its first and last change.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task ChangeTransport_OversizedChangeSet_SplitsWithoutLoss() {
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync(postgres: true);
        List<long> neighbours = [];
        for (int index = 0; index < 40; ++index)
            neighbours.Add(await fixture.MemberAsync(new string('t', 200)));
        long center = (await fixture.Nodes.CreateNode(new NodeDetails { Name = "center", Links = neighbours.ToArray() }, fixture.OwnerId)).Id;
        await fixture.SettleAsync();
        await using NodeChangeSubscription first = await Subscribe(fixture, neighbours[0]);
        await using NodeChangeSubscription last = await Subscribe(fixture, neighbours[^1]);
        await fixture.Nodes.Delete(center, fixture.OwnerId, false);
        await fixture.SettleAsync();
        Assert.That(first.Reader.TryRead(out _), Is.True);
        Assert.That(last.Reader.TryRead(out _), Is.True);
        Assert.That(first.Closed || last.Closed, Is.False);
    }

    /// <summary>Checks a single change too large for a notification ends the streams instead of being lost.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task ChangeTransport_OversizedSingleChange_ResetsStreams() {
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync(postgres: true);
        await using NodeChangeFeedConnection nodes = await OpenNodes(fixture);
        await using NodeChangeFeedConnection inbox = await OpenInbox(fixture);
        long member = (await fixture.Nodes.CreateNode(new NodeDetails { Name = "oversized", Type = new string('t', 9000), RootNodeId = fixture.RootId }, fixture.OwnerId)).Id;
        Assert.That(member, Is.GreaterThan(0));
        Assert.That(await nodes.Frame(), Is.EqualTo("<eof>"));
        Assert.That(await inbox.Frame(), Is.EqualTo("<eof>"));
    }

    static async Task Reconnected(NodeChangeFeedFixture fixture) {
        DateTime deadline = DateTime.UtcNow.AddSeconds(20);
        while (true) {
            try {
                await using NodeChangeSubscription probe = await Subscribe(fixture);
                return;
            } catch (ChangeStreamException) when (DateTime.UtcNow < deadline) {
                await Task.Delay(100);
            }
        }
    }

    static Task<NodeChangeSubscription> Subscribe(NodeChangeFeedFixture fixture, params long[] ids) =>
        fixture.Hub.SubscribeNodesAsync(fixture.Database, fixture.Key.Id, fixture.OwnerId, new NodeChangeFilter { RootNodeId = fixture.RootId, Id = ids }, default);

    static Task<MessageDetails> Send(JwtAuthFixture host, long recipient) =>
        host.Services.GetRequiredService<MessageService>().Create(recipient, new MessageDetails { RecipientId = recipient, Subject = "[test] transport", Body = "private" });

    static async Task<NodeChangeFeedConnection> OpenNodes(NodeChangeFeedFixture fixture) => await Ready(await NodeChangeFeedConnection.OpenAsync(fixture.Host, NodesPath(fixture), fixture.Key.PlaintextKey));

    static async Task<NodeChangeFeedConnection> OpenInbox(NodeChangeFeedFixture fixture, ApiKeyDetails? key = null) =>
        await Ready(await NodeChangeFeedConnection.OpenAsync(fixture.Host, InboxPath(), (key ?? fixture.Key).PlaintextKey));

    static async Task<NodeChangeFeedConnection> Ready(NodeChangeFeedConnection connection) {
        Assert.That(await connection.Frame(), Does.StartWith("event:ready\n"));
        return connection;
    }

    static string NodesPath(NodeChangeFeedFixture fixture) => Rest.PathQuery(new QueryParameters("rootNodeId", fixture.RootId), TestSetup.BaseUrl, "api", "v1", "nodechanges");

    static string InboxPath() => Rest.Path(TestSetup.BaseUrl, "api", "v1", "messagechanges");

    static string Database(NodeChangeFeedFixture fixture) => new NpgsqlConnectionStringBuilder(fixture.PostgresConnection).Database!;

    static Task AllowConnections(NodeChangeFeedFixture fixture, bool allowed) => ExecuteAdmin($"ALTER DATABASE \"{Database(fixture)}\" ALLOW_CONNECTIONS {allowed}");

    static async Task ExecuteAdmin(string sql) {
        await using NpgsqlConnection connection = new(Environment.GetEnvironmentVariable("POSTGRES_CONNECTION"));
        await connection.OpenAsync();
        await using NpgsqlCommand command = new(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    static PatchOperation Patch(string path, object value) => new() { Op = "replace", Path = path, Value = value };
}
