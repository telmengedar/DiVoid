using System.Net;
using System.Net.Sockets;
using Backend.Models.Auth;
using Backend.Models.Messages;
using Backend.Models.Nodes;
using Backend.Services.Auth;
using Backend.Services.Messages;
using Backend.Services.ChangeStreams;
using Backend.Services.Nodes;
using Backend.tests.Fixtures;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Pooshit.AspNetCore.Services.Patches;
using Pooshit.Http;
using Pooshit.Http.Paths;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Info;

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
        await fixture.SettleAsync();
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
                await other.Services.GetRequiredService<MessageService>().Delete(fixture.OwnerId, false, existing.Id!.Value);
                Assert.That(await inbox.Frame(), Is.EqualTo(Invalidate));
                break;
            case "authority":
                await other.Services.GetRequiredService<IApiKeyService>().UpdateApiKey(fixture.Key.Id!.Value, null, Patch("/enabled", false));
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
        Assert.That(fixture.Key.Id, Is.Not.EqualTo(fixture.OwnerId));
        await using NodeChangeFeedConnection nodes = await OpenNodes(fixture);
        await using NodeChangeFeedConnection inbox = await OpenInbox(fixture);
        switch (change) {
            case "key-disable": await fixture.Keys.UpdateApiKey(fixture.Key.Id!.Value, null, Patch("/enabled", false)); break;
            case "key-delete": await fixture.Keys.DeleteApiKey(fixture.Key.Id!.Value); break;
            case "key-owner": await fixture.Keys.UpdateApiKey(fixture.Key.Id!.Value, null, Patch("/userId", await fixture.AddUserAsync())); break;
            case "key-permissions": await fixture.Keys.UpdateApiKey(fixture.Key.Id!.Value, null, Patch("/permissions", Array.Empty<string>())); break;
            case "key-expiry": await fixture.Keys.UpdateApiKey(fixture.Key.Id!.Value, null, Patch("/expiresAt", DateTime.UtcNow.AddHours(1))); break;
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
        await fixture.Database.DBClient.NonQueryAsync("ALTER TABLE message RENAME TO message_withheld");
        try {
            Assert.That(fixture.PostgresScalar<bool>("SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname=current_database() AND application_name='divoid-change-listener'"), Is.True);
            Assert.That(await nodes.Frame(), Is.EqualTo("<eof>"));
            Assert.That(await inbox.Frame(), Is.EqualTo("<eof>"));
            using HttpResponseMessage refusedNodes = await fixture.HttpService().Get<HttpResponseMessage>(NodesPath(fixture), fixture.Options());
            Assert.That(refusedNodes.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
            Assert.That(await refusedNodes.Content.ReadAsStringAsync(), Does.Contain("graph_change_unavailable"));
            using HttpResponseMessage refusedInbox = await fixture.HttpService().Get<HttpResponseMessage>(InboxPath(), fixture.Options());
            Assert.That(refusedInbox.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
            Assert.That(await refusedInbox.Content.ReadAsStringAsync(), Does.Contain("inbox_changes_unavailable"));
        } finally {
            await fixture.Database.DBClient.NonQueryAsync("ALTER TABLE message_withheld RENAME TO message");
        }
        await Reconnected(fixture);
        await using NodeChangeFeedConnection freshInbox = await OpenInbox(fixture);
        await using NodeChangeFeedConnection freshNodes = await OpenNodes(fixture);
        await Send(fixture.Host, fixture.OwnerId);
        await fixture.MemberAsync();
        Assert.That(await freshInbox.Frame(), Is.EqualTo(Invalidate));
        Assert.That(await freshNodes.Frame(), Is.EqualTo(Invalidate));
    }

    /// <summary>Checks a change set too large for one notification reaches the selectors of its first and last change.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task ChangeTransport_OversizedChangeSet_SplitsWithoutLoss() {
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync(postgres: true);
        List<long> neighbours = [];
        for (int index = 0; index < 40; ++index)
            neighbours.Add(await fixture.MemberAsync(new string('t', 200)));
        long center = (await fixture.Nodes.CreateNode(new NodeDetails { Name = "center", Links = neighbours.ToArray() }, fixture.OwnerId)).Id!.Value;
        await fixture.SettleAsync();
        await using NodeChangeFeedConnection first = await OpenNodes(fixture, "id", neighbours[0]);
        await using NodeChangeFeedConnection last = await OpenNodes(fixture, "id", neighbours[^1]);
        await fixture.Nodes.Delete(center, fixture.OwnerId, false);
        Assert.That(await first.Frame(), Is.EqualTo(Invalidate));
        Assert.That(await last.Frame(), Is.EqualTo(Invalidate));
    }

    /// <summary>Checks a type name no filter can select still invalidates, and the longest selectable one still selects.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task ChangeTransport_LongTypeName_KeepsStreamsOpen() {
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync(postgres: true);
        string longest = new('s', 128);
        await using NodeChangeFeedConnection nodes = await OpenNodes(fixture);
        await using NodeChangeFeedConnection selecting = await OpenNodes(fixture, "type", longest);
        await using NodeChangeFeedConnection inbox = await OpenInbox(fixture);
        long member = await fixture.MemberAsync(new string('t', 9000));
        Assert.That(await nodes.Frame(), Is.EqualTo(Invalidate));
        await fixture.Nodes.Patch(member, [Patch("/type", new string('u', 9000))], fixture.OwnerId, false, default);
        Assert.That(await nodes.Frame(), Is.EqualTo(Invalidate));
        Task<string> selected = selecting.Frame();
        await Task.Delay(150);
        Assert.That(selected.IsCompleted, Is.False);
        await fixture.MemberAsync(longest);
        Assert.That(await selected, Is.EqualTo(Invalidate));
        await Send(fixture.Host, fixture.OwnerId);
        Assert.That(await inbox.Frame(), Is.EqualTo(Invalidate));
    }

    /// <summary>Checks a payload which is no change ends every stream and logs why.</summary>
    /// <param name="payload">The foreign payload.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase(""), TestCase("no change"), Parallelizable]
    public async Task ChangeTransport_UnreadablePayload_ResetsStreamsAndLogsCause(string payload) {
        ListLogger<ChangeListener> log = new();
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync(postgres: true,
            configureServices: services => services.AddSingleton<ILogger<ChangeListener>>(log));
        await using NodeChangeFeedConnection nodes = await OpenNodes(fixture);
        await using NodeChangeFeedConnection inbox = await OpenInbox(fixture);
        await fixture.Database.DBClient.NonQueryAsync("SELECT pg_notify('divoid_changes_v1_' || 'message'::regclass::oid::text, @1)", payload);
        Assert.That(await nodes.Frame(), Is.EqualTo("<eof>"));
        Assert.That(await inbox.Frame(), Is.EqualTo("<eof>"));
        int unreadable = Array.IndexOf(log.Messages, "event=changes.record.unreadable");
        Assert.That(unreadable, Is.Not.Negative);
        Assert.That(log.Exceptions[unreadable], Is.InstanceOf<FormatException>());
    }

    /// <summary>Checks node streams and inbox streams of one key do not use up each other's capacity.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task ChangeTransport_Capacity_CountsStreamKindsSeparately() {
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync();
        List<NodeChangeFeedConnection> streams = [];
        try {
            for (int index = 0; index < 2; ++index)
                streams.Add(await OpenNodes(fixture));
            for (int index = 0; index < 2; ++index)
                streams.Add(await OpenInbox(fixture));
            for (int index = 0; index < 6; ++index)
                streams.Add(await OpenNodes(fixture));
            using HttpResponseMessage inbox = await fixture.HttpService().Get<HttpResponseMessage>(InboxPath(), fixture.Options());
            Assert.That(inbox.StatusCode, Is.EqualTo(HttpStatusCode.TooManyRequests));
            using HttpResponseMessage nodes = await fixture.HttpService().Get<HttpResponseMessage>(NodesPath(fixture), fixture.Options());
            Assert.That(nodes.StatusCode, Is.EqualTo(HttpStatusCode.TooManyRequests));
        } finally {
            foreach (NodeChangeFeedConnection stream in streams)
                await stream.DisposeAsync();
        }
    }

    /// <summary>Checks a starting process waits for the outcome of its first attempt to listen.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task StartAsync_ListenerStillConnecting_WaitsForFirstAttempt() {
        using TcpListener server = new(IPAddress.Loopback, 0);
        server.Start();
        string connection = new NpgsqlConnectionStringBuilder {
            Host = "127.0.0.1", Port = ((IPEndPoint)server.LocalEndpoint).Port, Username = "nobody", SslMode = SslMode.Disable, GssEncryptionMode = GssEncryptionMode.Disable, Pooling = false
        }.ConnectionString;
        ChangeListener listener = new(new EntityManager(ClientFactory.Create(() => new NpgsqlConnection(connection), new PostgreInfo(), true)), new ChangeHub(), NullLogger<ChangeListener>.Instance);
        Task starting = Task.Run(() => listener.StartAsync(default));
        using (TcpClient session = await server.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(5))) {
            await Task.Delay(150);
            Assert.That(starting.IsCompleted, Is.False);
            server.Stop();
        }
        await starting.WaitAsync(TimeSpan.FromSeconds(5));
        await listener.StopAsync(default);
    }

    static async Task Reconnected(NodeChangeFeedFixture fixture) {
        HttpOptions options = fixture.Options();
        options.CompletionOption = HttpCompletionOption.ResponseHeadersRead;
        DateTime deadline = DateTime.UtcNow.AddSeconds(20);
        HttpStatusCode status = HttpStatusCode.ServiceUnavailable;
        while (status != HttpStatusCode.OK && DateTime.UtcNow < deadline) {
            await Task.Delay(100);
            using HttpResponseMessage response = await fixture.HttpService().Get<HttpResponseMessage>(NodesPath(fixture), options);
            status = response.StatusCode;
        }
        Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
    }

    static Task<MessageDetails> Send(JwtAuthFixture host, long recipient) =>
        host.Services.GetRequiredService<MessageService>().Create(recipient, new MessageDetails { RecipientId = recipient, Subject = "[test] transport", Body = "private" });

    static async Task<NodeChangeFeedConnection> OpenNodes(NodeChangeFeedFixture fixture) =>
        await Ready(await NodeChangeFeedConnection.OpenAsync(fixture.Host, NodesPath(fixture), fixture.Key.PlaintextKey));

    static async Task<NodeChangeFeedConnection> OpenNodes(NodeChangeFeedFixture fixture, string selector, object value) {
        QueryParameters selection = new("rootNodeId", fixture.RootId);
        selection.Add(selector, value);
        return await Ready(await NodeChangeFeedConnection.OpenAsync(fixture.Host, Rest.PathQuery(selection, TestSetup.BaseUrl, "api", "v1", "nodechanges"), fixture.Key.PlaintextKey));
    }

    static async Task<NodeChangeFeedConnection> OpenInbox(NodeChangeFeedFixture fixture, ApiKeyDetails? key = null) =>
        await Ready(await NodeChangeFeedConnection.OpenAsync(fixture.Host, InboxPath(), (key ?? fixture.Key).PlaintextKey));

    static async Task<NodeChangeFeedConnection> Ready(NodeChangeFeedConnection connection) {
        Assert.That(await connection.Frame(), Does.StartWith("event:ready\n"));
        return connection;
    }

    static string NodesPath(NodeChangeFeedFixture fixture) => Rest.PathQuery(new QueryParameters("rootNodeId", fixture.RootId), TestSetup.BaseUrl, "api", "v1", "nodechanges");

    static string InboxPath() => Rest.Path(TestSetup.BaseUrl, "api", "v1", "messagechanges");

    static PatchOperation Patch(string path, object value) => new() { Op = "replace", Path = path, Value = value };
}
