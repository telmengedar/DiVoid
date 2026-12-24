using Pooshit.Ocelot.Tokens;
using Microsoft.AspNetCore.Hosting;
using Backend.Models.Messages;
using Pooshit.Ocelot.Clients;
using Pooshit.AspNetCore.Services.Patches;
using Microsoft.Data.Sqlite;
using Backend.Services.Embeddings;
using Backend.Services.Users;
using Backend.Services.ChangeStreams;
using Backend.Services.NodeChanges;
using Backend.Services.Transactions;
using Backend.Errors.Exceptions;
using System.Net;
using Pooshit.Http;
using Pooshit.Http.Paths;
using Backend.Models.Auth;
using Backend.Models.Nodes;
using Backend.Models.Users;
using Backend.Services.Auth;
using Backend.Services.Nodes;
using Backend.tests.Fixtures;
using Microsoft.Extensions.DependencyInjection;
using Pooshit.Ocelot.Entities;

namespace Backend.tests.Tests;

/// <summary>Exercises the authenticated producer-driven graph feed through actual HTTP mutations.</summary>
[TestFixture, Parallelizable]
public class NodeChangeFeedTests {
    /// <summary>Checks a newly created scoped type wakes a real stream without a prior node hook.</summary>
    /// <returns>The asynchronous test operation.</returns>
    [Test, Parallelizable]
    public async Task NodeChanges_CreateWithoutLinksAndInitialMembership_Wakes() {
        using JwtAuthFixture fixture = new();
        long ownerId = await fixture.EntityManager.Insert<User>().Columns(user => user.Name, user => user.Enabled, user => user.CreatedAt)
            .Values("feed-owner", true, DateTime.UtcNow).ReturnID().ExecuteAsync();
        INodeService nodes = fixture.Services.GetRequiredService<INodeService>();
        long root = (await nodes.CreateNode(new NodeDetails { Name = "private-root", Access = NodeAccess.None }, ownerId)).Id;
        ApiKeyDetails key = await fixture.Services.GetRequiredService<IApiKeyService>().CreateApiKey(new ApiKeyParameters {
            UserId = ownerId, Permissions = ["read", "write"]
        });
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
        await using NodeChangeFeedConnection stream = await NodeChangeFeedConnection.OpenAsync(fixture, FeedPath(root, new QueryParameters("type", "configuration")), key.PlaintextKey, deadline.Token);
        Assert.That(await stream.Frame(), Is.EqualTo("event:ready\ndata:{\"version\":1,\"coverage\":\"this-process\",\"replay\":false,\"resyncRequired\":true}"));
        using HttpResponseMessage created = await fixture.HttpService().Post<NodeDetails, HttpResponseMessage>(Rest.Path(TestSetup.BaseUrl, "api", "nodes"), new NodeDetails {
            Name = "private-config-value", Type = "configuration", RootNodeId = root, Access = NodeAccess.None
        }, new HttpOptions { TokenProvider = new NodeChangeTokenProvider(key.PlaintextKey) });
        Assert.That(created.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await stream.Frame(), Is.EqualTo("event:invalidate\ndata:{}"));
    }

    /// <summary>Checks the actual HTTP producer and stream on each qualified provider.</summary>
    /// <param name="postgres">Whether PostgreSQL is selected.</param>
    /// <param name="sharedCache">Whether SQLite shared-cache locking is selected.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase(false, false), TestCase(false, true), TestCase(true, false), Parallelizable]
    public async Task NodeChangesHttp_RealProducerAndEmptyFrames(bool postgres, bool sharedCache) {
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync(postgres, sharedCache);
        await using NodeChangeFeedConnection stream = await Connect(fixture, new QueryParameters("type", "configuration"));
        Assert.That(stream.Response.Content.Headers.ContentType!.MediaType, Is.EqualTo("text/event-stream"));
        Assert.That(stream.Response.Headers.CacheControl!.NoStore, Is.True);
        Assert.That(stream.Response.Headers.GetValues("X-Accel-Buffering"), Is.EqualTo(new[] { "no" }));
        using HttpResponseMessage created = await fixture.HttpService().Post<NodeDetails, HttpResponseMessage>(Rest.Path(TestSetup.BaseUrl, "api", "nodes"), new NodeDetails {
            Name = "private-value-canary", Type = "configuration", RootNodeId = fixture.RootId, Access = NodeAccess.None
        }, fixture.Options());
        Assert.That(created.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await stream.Frame(), Is.EqualTo("event:invalidate\ndata:{}"));
    }

    /// <summary>Checks exact root/type selection and entry or exit independently of category filtering.</summary>
    /// <param name="postgres">Whether PostgreSQL is selected.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase(false), TestCase(true), Parallelizable]
    public async Task NodeChangesFilters_RootIdsTypesAndLifecycle(bool postgres) {
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync(postgres);
        await using NodeChangeSubscription sub = await Subscribe(fixture, new NodeChangeFilter { RootNodeId = fixture.RootId, Type = ["selected"], Events = NodeHookEvents.Status });
        long id = await fixture.MemberAsync("different");
        await Clean(fixture, sub);
        await fixture.Nodes.Patch(id, [Patch("/type", "selected")], fixture.OwnerId, false, default);
        await Dirty(fixture, sub);
        await fixture.Nodes.Patch(id, [Patch("/name", "changed")], fixture.OwnerId, false, default);
        await Clean(fixture, sub);
        await fixture.Nodes.Patch(id, [Patch("/status", "private-status")], fixture.OwnerId, false, default);
        await Dirty(fixture, sub);
        long other = (await fixture.Nodes.CreateNode(new NodeDetails { Name = "other-root" }, fixture.OwnerId)).Id;
        await fixture.Nodes.Patch(id, [Patch("/rootNodeId", other)], fixture.OwnerId, false, default);
        await Dirty(fixture, sub);
        await fixture.Nodes.Patch(id, [Patch("/status", "outside")], fixture.OwnerId, false, default);
        await Clean(fixture, sub);
        await fixture.Nodes.Patch(id, [Patch("/rootNodeId", fixture.RootId)], fixture.OwnerId, false, default);
        await Dirty(fixture, sub);
        await fixture.Nodes.Delete(id, fixture.OwnerId, false);
        await Dirty(fixture, sub);
    }

    /// <summary>Checks initial links, content, edge changes, positions and no-op suppression.</summary>
    /// <param name="postgres">Whether PostgreSQL is selected.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase(false), TestCase(true), Parallelizable]
    public async Task NodeChanges_ActualMutationPathCoverage(bool postgres) {
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync(postgres);
        long group = await fixture.MemberAsync("group");
        await using NodeChangeSubscription sub = await Subscribe(fixture, new NodeChangeFilter { RootNodeId = fixture.RootId });
        long id = (await fixture.Nodes.CreateNode(new NodeDetails { Name = "member", RootNodeId = fixture.RootId, Links = [group] }, fixture.OwnerId)).Id;
        await Dirty(fixture, sub);
        await Clean(fixture, sub);
        await fixture.Nodes.LinkNodes(id, group, fixture.OwnerId, false);
        await Clean(fixture, sub);
        await fixture.Nodes.Patch(id, [Patch("/name", "member")], fixture.OwnerId, false, default);
        await Clean(fixture, sub);
        using MemoryStream body = new("private-content"u8.ToArray());
        await fixture.Nodes.UploadContent(id, "text/plain", body, fixture.OwnerId, false);
        await Dirty(fixture, sub);
        using MemoryStream identical = new("private-content"u8.ToArray());
        await fixture.Nodes.UploadContent(id, "text/plain", identical, fixture.OwnerId, false);
        await Clean(fixture, sub);
        await fixture.Nodes.PatchContent(id, [new ContentEdit { Unit = ContentEditUnit.Char, Start = 0, Length = 7, Value = "edited" }], fixture.OwnerId, false, default);
        await Dirty(fixture, sub);
        await fixture.Nodes.PatchLink(id, group, [Patch("/context", "private-edge")], fixture.OwnerId, false, default);
        await Dirty(fixture, sub);
        await fixture.Nodes.UnlinkNodes(id, group, fixture.OwnerId, false);
        await Dirty(fixture, sub);
        await fixture.Nodes.UnlinkNodes(id, group, fixture.OwnerId, false);
        await Clean(fixture, sub);
        long positioned = await fixture.MemberAsync();
        await Dirty(fixture, sub);
        await fixture.Nodes.PositionUnpositionedNode(positioned, 20, 30, default);
        await Dirty(fixture, sub);
        await fixture.Nodes.PositionUnpositionedNode(positioned, 20, 30, default);
        await Clean(fixture, sub);
        await fixture.Nodes.LinkNodes(id, group, fixture.OwnerId, false);
        await Dirty(fixture, sub);
        await fixture.Nodes.Delete(id, fixture.OwnerId, false);
        await Dirty(fixture, sub);
    }

    /// <summary>Checks disposing a graph-feed fixture leaves the pooled connections of an unrelated SQLite database populated.</summary>
    /// <param name="sharedCache">Whether the disposed fixture uses SQLite shared-cache mode.</param>
    /// <returns>The asynchronous test operation.</returns>
    [TestCase(false), TestCase(true), Parallelizable]
    public async Task Dispose_ForeignSqlitePool_StaysPopulated(bool sharedCache) {
        List<SqliteConnection> opened = new();
        using ForeignSqliteDatabase foreign = await ForeignSqliteDatabase.CreateAsync(opened.Add);
        Assert.That(opened, Is.Not.Empty);
        string connectionString = opened[0].ConnectionString;
        foreach (SqliteConnection connection in opened)
            connection.Dispose();
        (await NodeChangeFeedFixture.CreateAsync(sharedCache: sharedCache)).Dispose();
        using SqliteConnection writer = new(new SqliteConnectionStringBuilder(connectionString) { Pooling = false }.ConnectionString);
        writer.Open();
        using SqliteCommand exclusive = writer.CreateCommand();
        exclusive.CommandText = "BEGIN EXCLUSIVE";
        exclusive.ExecuteNonQuery();
        List<SqliteConnection> readers = new();
        try {
            int prepared = 0;
            for (int i = 0; i < opened.Count; ++i) {
                SqliteConnection reader = new(connectionString);
                readers.Add(reader);
                reader.Open();
                if (SQLitePCL.raw.sqlite3_prepare_v2(reader.Handle, "SELECT subject FROM message", out SQLitePCL.sqlite3_stmt statement) == SQLitePCL.raw.SQLITE_OK)
                    ++prepared;
                statement?.Dispose();
            }
            Assert.That(prepared, Is.Positive, "A foreign graph-feed fixture dispose emptied the pool of an unrelated SQLite database.");
        } finally {
            exclusive.CommandText = "ROLLBACK";
            exclusive.ExecuteNonQuery();
            foreach (SqliteConnection reader in readers)
                reader.Dispose();
        }
    }

    /// <summary>Checks API keys cannot inherit DB-user admin grants and JWT identities cannot select key authority.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task NodeChangesHttp_RequiresCurrentApiKeyReadAndReadableRoot() {
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync();
        long dbAdmin = await fixture.AddUserAsync("[\"admin\"]");
        ApiKeyDetails limited = await fixture.AddKeyAsync(dbAdmin, ["read"]);
        IHttpService http = fixture.HttpService();
        using HttpResponseMessage invisible = await http.Get<HttpResponseMessage>(FeedPath(fixture.RootId), fixture.Options(limited));
        Assert.That(invisible.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        using HttpResponseMessage wrongIdentity = await http.Get<HttpResponseMessage>(FeedPath(fixture.RootId), new HttpOptions { TokenProvider = new NodeChangeTokenProvider(fixture.Host.MintToken(userId: dbAdmin)) });
        Assert.That(wrongIdentity.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        ApiKeyDetails admin = await fixture.AddKeyAsync(dbAdmin, ["admin"]);
        await using NodeChangeFeedConnection authorized = await Connect(fixture, key: admin);
        using HttpResponseMessage denied = await http.Get<HttpResponseMessage>(FeedPath(fixture.RootId), new HttpOptions());
        Assert.That(denied.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    /// <summary>Checks an authentication-disabled host does not admit an anonymous stream.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task NodeChangesHttp_AuthDisabledNeverBypassesKeyIdentity() {
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync(authEnabled: false);
        using HttpResponseMessage response = await fixture.HttpService().Get<HttpResponseMessage>(FeedPath(fixture.RootId), fixture.Options());
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    /// <summary>Checks malformed filters and unsupported resume fields fail before ready.</summary>
    /// <param name="field">The invalid query field.</param>
    /// <param name="value">The invalid query value.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase("unknown", "x"), TestCase("cursor", "1"), TestCase("resume", "1"), TestCase("id", "0"), TestCase("id", "true"), TestCase("events", "16"), TestCase("type", " "), Parallelizable]
    public async Task NodeChangesHttp_InvalidFilters_NoReady(string field, string value) {
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync();
        using HttpResponseMessage response = await fixture.HttpService().Get<HttpResponseMessage>(FeedPath(fixture.RootId, new QueryParameters(field, value)), fixture.Options());
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(response.Content.Headers.ContentType!.MediaType, Is.Not.EqualTo("text/event-stream"));
    }

    /// <summary>Checks replay headers and selector bounds cannot be silently ignored.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task NodeChangesHttp_RejectsReplayAndSelectorOverflow() {
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync();
        IHttpService http = fixture.HttpService();
        using HttpRequestMessage request = await http.CreateRequest(FeedPath(fixture.RootId), HttpMethod.Get, fixture.Options());
        request.Headers.Add("Last-Event-ID", "1");
        using HttpResponseMessage replay = await http.Send<HttpResponseMessage>(request, fixture.Options());
        Assert.That(replay.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        using HttpResponseMessage ids = await http.Get<HttpResponseMessage>(FeedPath(fixture.RootId, new QueryParameters("id", string.Join(',', Enumerable.Range(1, 65)))), fixture.Options());
        Assert.That(ids.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        using HttpResponseMessage types = await http.Get<HttpResponseMessage>(FeedPath(fixture.RootId, new QueryParameters("type", string.Join(',', Enumerable.Range(1, 17).Select(value => "t" + value)))), fixture.Options());
        Assert.That(types.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
    }

    /// <summary>Checks explicit IDs are direct readable members and combine with exact types by OR.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task NodeChangesFilters_ExplicitIdsOrTypesAndDirectRootOnly() {
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync();
        long explicitId = await fixture.MemberAsync("anchor");
        await using NodeChangeSubscription sub = await Subscribe(fixture, new NodeChangeFilter { RootNodeId = fixture.RootId, Id = [explicitId, explicitId], Type = ["dynamic"] });
        await fixture.Nodes.Patch(explicitId, [Patch("/name", "changed")], fixture.OwnerId, false, default);
        await Dirty(fixture, sub);
        await fixture.MemberAsync("other");
        await Clean(fixture, sub);
        await fixture.MemberAsync("dynamic");
        await Dirty(fixture, sub);
        long indirect = (await fixture.Nodes.CreateNode(new NodeDetails { Name = "indirect", Type = "dynamic", Links = [fixture.RootId] }, fixture.OwnerId)).Id;
        await Clean(fixture, sub);
        Assert.ThrowsAsync<Pooshit.AspNetCore.Services.Errors.Exceptions.NotFoundException<Node>>(async () => {
            await using NodeChangeSubscription invalid = await Subscribe(fixture, new NodeChangeFilter { RootNodeId = fixture.RootId, Id = [indirect] });
        });
    }

    /// <summary>Checks current key and user authority changes close both idle and queued streams.</summary>
    /// <param name="scenario">The supported revocation producer.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase("key-enabled"), TestCase("key-permissions"), TestCase("key-owner"), TestCase("key-expiry"), TestCase("key-delete")]
    [TestCase("user-enabled"), TestCase("user-permissions"), TestCase("user-delete"), TestCase("root-owner"), TestCase("root-delete"), TestCase("explicit-id"), Parallelizable]
    public async Task NodeChanges_IdleKeyUserRevocation_ClosesWithoutDiscoveryReads(string scenario) {
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync();
        long member = await fixture.MemberAsync();
        await using NodeChangeSubscription sub = await Subscribe(fixture, new NodeChangeFilter { RootNodeId = fixture.RootId, Id = [member] });
        await fixture.Nodes.Patch(member, [Patch("/name", "queued")], fixture.OwnerId, false, default);
        Assert.That(sub.Reader.TryPeek(out _), Is.True);
        switch (scenario) {
            case "key-enabled": await fixture.Keys.UpdateApiKey(fixture.Key.Id, Patch("/enabled", false)); break;
            case "key-permissions": await fixture.Keys.UpdateApiKey(fixture.Key.Id, Patch("/permissions", Array.Empty<string>())); break;
            case "key-owner": await fixture.Keys.UpdateApiKey(fixture.Key.Id, Patch("/userId", await fixture.AddUserAsync())); break;
            case "key-expiry": await fixture.Keys.UpdateApiKey(fixture.Key.Id, Patch("/expiresAt", DateTime.UtcNow.AddHours(2))); break;
            case "key-delete": await fixture.Keys.DeleteApiKey(fixture.Key.Id); break;
            case "user-enabled": await fixture.Users.UpdateUser(fixture.OwnerId, Patch("/enabled", false)); break;
            case "user-permissions": await fixture.Users.UpdateUser(fixture.OwnerId, Patch("/permissions", new[] { "admin" })); break;
            case "user-delete": await fixture.Users.DeleteUser(fixture.OwnerId); break;
            case "root-owner": await fixture.Nodes.Patch(fixture.RootId, [Patch("/ownerId", await fixture.AddUserAsync())], fixture.OwnerId, true, default); break;
            case "root-delete": await fixture.Nodes.Delete(fixture.RootId, fixture.OwnerId, false); break;
            case "explicit-id": await fixture.Nodes.Delete(member, fixture.OwnerId, false); break;
        }
        Assert.That(sub.Closed, Is.True);
        Assert.That(fixture.Hub.Admit(sub), Is.False);
    }

    /// <summary>Checks unreadable type membership stays private while visible entry and exit invalidate.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task NodeChanges_RootAndNodeReadLoss_NoPostRevokeAdmission() {
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync();
        await fixture.Nodes.Patch(fixture.RootId, [Patch("/access", "Read")], fixture.OwnerId, false, default);
        long reader = await fixture.AddUserAsync();
        ApiKeyDetails key = await fixture.AddKeyAsync(reader, ["read"]);
        await using NodeChangeSubscription sub = await Subscribe(fixture, new NodeChangeFilter { RootNodeId = fixture.RootId, Type = ["configuration"], Events = NodeHookEvents.Status }, key, reader);
        long hidden = await fixture.MemberAsync();
        await Clean(fixture, sub);
        await fixture.Nodes.Patch(hidden, [Patch("/access", "Read")], fixture.OwnerId, false, default);
        await Dirty(fixture, sub);
        await fixture.Nodes.Patch(hidden, [Patch("/access", "None")], fixture.OwnerId, false, default);
        await Dirty(fixture, sub);
        await fixture.Nodes.Patch(hidden, [Patch("/status", "hidden-status-canary")], fixture.OwnerId, false, default);
        await Clean(fixture, sub);
        await fixture.Nodes.Patch(fixture.RootId, [Patch("/access", "None")], fixture.OwnerId, false, default);
        Assert.That(sub.Closed, Is.True);
        Assert.That(fixture.Hub.Admit(sub), Is.False);
    }

    /// <summary>Checks a far future key lifetime remains valid and one short deadline closes without reads.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task NodeChanges_ExpiryDeadlineSupportsAllLifetimesWithoutPolling() {
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync();
        await fixture.Keys.UpdateApiKey(fixture.Key.Id, Patch("/expiresAt", DateTime.MaxValue));
        await using (NodeChangeFeedConnection distant = await Connect(fixture)) {
            await fixture.MemberAsync();
            Assert.That(await distant.Frame(), Is.EqualTo("event:invalidate\ndata:{}"));
        }
        await fixture.Keys.UpdateApiKey(fixture.Key.Id, Patch("/expiresAt", DateTime.UtcNow.AddSeconds(1)));
        await using NodeChangeSubscription sub = await Subscribe(fixture, new NodeChangeFilter { RootNodeId = fixture.RootId });
        int reads = fixture.Probe.Reads;
        await Task.Delay(TimeSpan.FromSeconds(1.2));
        Assert.That(sub.Closed, Is.True);
        Assert.That(fixture.Probe.Reads, Is.EqualTo(reads));
        Assert.That(fixture.Hub.Admit(sub), Is.False);
    }

    /// <summary>Checks capacity-one coalescing preserves changes after a writer takes its pending signal.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task NodeChanges_DirtyMailboxCoalescesAndPreservesDuringWrite() {
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync();
        await using NodeChangeSubscription sub = await Subscribe(fixture, new NodeChangeFilter { RootNodeId = fixture.RootId });
        for (int index = 0; index < 25; ++index)
            await fixture.MemberAsync();
        await Dirty(fixture, sub);
        await Clean(fixture, sub);
        Assert.That(fixture.Hub.Admit(sub), Is.True);
        await fixture.MemberAsync();
        await Dirty(fixture, sub);
        await Clean(fixture, sub);
    }

    /// <summary>Checks each connected socket has independent capacity and cancellation releases its slot.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task NodeChanges_ConnectionCapacityCancellationAndIndependentOwners() {
        NodeChangeDisconnectSignal disconnected = new();
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync(configureServices: services => services.AddSingleton<IStartupFilter>(disconnected));
        List<NodeChangeFeedConnection> streams = [];
        try {
            for (int index = 0; index < 8; ++index)
                streams.Add(await Connect(fixture));
            using HttpResponseMessage denied = await fixture.HttpService().Get<HttpResponseMessage>(FeedPath(fixture.RootId), fixture.Options());
            Assert.That(denied.StatusCode, Is.EqualTo(HttpStatusCode.TooManyRequests));
            await fixture.MemberAsync();
            foreach (NodeChangeFeedConnection stream in streams)
                Assert.That(await stream.Frame(), Is.EqualTo("event:invalidate\ndata:{}"));
            await streams[0].DisposeAsync();
            streams.RemoveAt(0);
            await disconnected.Completed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await using NodeChangeFeedConnection replacement = await Connect(fixture);
        } finally {
            foreach (NodeChangeFeedConnection stream in streams)
                await stream.DisposeAsync();
        }
    }

    /// <summary>Checks the global connection bound and shutdown release without a persisted subscription.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task NodeChanges_GlobalCapacityAndShutdown() {
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync();
        List<NodeChangeSubscription> subscriptions = [];
        try {
            for (int keyIndex = 0; keyIndex < 16; ++keyIndex) {
                ApiKeyDetails key = await fixture.AddKeyAsync(fixture.OwnerId, ["read"]);
                for (int index = 0; index < 8; ++index)
                    subscriptions.Add(await Subscribe(fixture, new NodeChangeFilter { RootNodeId = fixture.RootId }, key));
            }
            ApiKeyDetails overflow = await fixture.AddKeyAsync(fixture.OwnerId, ["read"]);
            ChangeStreamException? failure = Assert.ThrowsAsync<ChangeStreamException>(async () => {
                await using NodeChangeSubscription unexpected = await Subscribe(fixture, new NodeChangeFilter { RootNodeId = fixture.RootId }, overflow);
            });
            Assert.That(failure!.Status, Is.EqualTo(HttpStatusCode.TooManyRequests));
            await fixture.Hub.StopAsync(default);
            Assert.That(subscriptions.All(sub => sub.Closed), Is.True);
        } finally {
            foreach (NodeChangeSubscription sub in subscriptions)
                await sub.DisposeAsync();
        }
    }

    /// <summary>Checks the current committed generation rejects stale positive and negative authority snapshots.</summary>
    /// <param name="postgres">Whether PostgreSQL is selected.</param>
    /// <param name="negative">Whether an initially denied key gains read authority.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase(false, false), TestCase(true, false), TestCase(false, true), TestCase(true, true), Parallelizable]
    public async Task NodeChanges_RegistrationGenerationFence_NoStaleGrantOrNegative(bool postgres, bool negative) {
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync(postgres);
        if (negative)
            await fixture.Keys.UpdateApiKey(fixture.Key.Id, Patch("/permissions", Array.Empty<string>()));
        TaskCompletionSource paused = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int entered = 0;
        fixture.Probe.BeforeRead = async sql => {
            bool match = sql.Contains(negative ? "divoid_user" : "node", StringComparison.OrdinalIgnoreCase);
            if (match && Interlocked.Exchange(ref entered, 1) == 0) {
                paused.SetResult();
                await release.Task;
            }
        };
        Task<NodeChangeSubscription> registering = Task.Run(() => Subscribe(fixture, new NodeChangeFilter { RootNodeId = fixture.RootId }));
        await paused.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await fixture.Keys.UpdateApiKey(fixture.Key.Id, Patch("/permissions", negative ? new[] { "read" } : Array.Empty<string>()));
        await fixture.SettleAsync();
        release.SetResult();
        if (negative) {
            await using NodeChangeSubscription accepted = await registering.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.That(accepted.Closed, Is.False);
        } else {
            Assert.ThrowsAsync<Backend.Errors.Exceptions.AuthorizationFailedException>(async () => await registering.WaitAsync(TimeSpan.FromSeconds(5)));
        }
        Assert.That(entered, Is.EqualTo(1));
    }

    /// <summary>Checks four actual authority commits exhaust the fence without a registration leak.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task NodeChanges_RegistrationGenerationConflicts_AreBounded() {
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync();
        int conflicts = 0;
        int inside = 0;
        fixture.Probe.BeforeRead = async sql => {
            if (sql.Contains("divoid_user", StringComparison.OrdinalIgnoreCase) && Volatile.Read(ref conflicts) < 4 && Interlocked.Exchange(ref inside, 1) == 0) {
                int conflict = Interlocked.Increment(ref conflicts);
                await fixture.Users.UpdateUser(fixture.OwnerId, Patch("/email", "change-" + conflict));
                Volatile.Write(ref inside, 0);
            }
        };
        ChangeStreamException? failure = Assert.ThrowsAsync<ChangeStreamException>(async () => {
            await using NodeChangeSubscription unexpected = await Subscribe(fixture, new NodeChangeFilter { RootNodeId = fixture.RootId });
        });
        Assert.That(failure!.Status, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
        Assert.That(failure.Code, Is.EqualTo("graph_change_registration_busy"));
        Assert.That(conflicts, Is.EqualTo(4));
        fixture.Probe.BeforeRead = null;
        await using NodeChangeSubscription stable = await Subscribe(fixture, new NodeChangeFilter { RootNodeId = fixture.RootId });
        Assert.That(stable.Closed, Is.False);
    }

    /// <summary>Checks a registration reading beside a prepared writer never blocks its commit or keeps lost authority.</summary>
    /// <param name="postgres">Whether PostgreSQL is selected.</param>
    /// <param name="sharedCache">Whether SQLite uses shared cache.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase(false, false), TestCase(false, true), TestCase(true, false), Parallelizable]
    public async Task NodeChanges_SqliteRollbackJournalAndSharedCache_NoGateDbLockInversion(bool postgres, bool sharedCache) {
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync(postgres, sharedCache);
        long other = await fixture.AddUserAsync();
        Task<NodeChangeSubscription>? registering = null;
        await fixture.Host.Services.GetRequiredService<UnitOfWorkRunner>().RunAsync(async work => {
            Node before = await fixture.Database.Load<Node>().Where(node => node.Id == fixture.RootId).ExecuteEntityAsync(work.Transaction);
            await fixture.Database.Update<Node>().Set(node => node.OwnerId == other).Where(node => node.Id == fixture.RootId).ExecuteAsync(work.Transaction);
            Node after = await fixture.Database.Load<Node>().Where(node => node.Id == fixture.RootId).ExecuteEntityAsync(work.Transaction);
            await work.RecordAsync(before, after);
            registering = Task.Run(() => Subscribe(fixture, new NodeChangeFilter { RootNodeId = fixture.RootId }));
            await Task.Delay(50);
        }, serializable: false).WaitAsync(TimeSpan.FromSeconds(5));
        try {
            await using NodeChangeSubscription acceptedBeforeCommit = await registering!.WaitAsync(TimeSpan.FromSeconds(5));
            await fixture.SettleAsync();
            Assert.That(acceptedBeforeCommit.Closed, Is.True);
        } catch (ChangeStreamException exception) {
            Assert.That(exception.Status, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
        } catch (Pooshit.AspNetCore.Services.Errors.Exceptions.NotFoundException<Node>) {
        }
    }

    /// <summary>Checks a commit which SQLite rejects terminates continuity without replay.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task NodeChanges_FailedSqliteCommit_ResetsContinuity() {
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync();
        await fixture.Database.DBClient.NonQueryAsync("CREATE TABLE feed_parent(id INTEGER PRIMARY KEY)");
        await fixture.Database.DBClient.NonQueryAsync("CREATE TABLE feed_child(parent INTEGER REFERENCES feed_parent(id) DEFERRABLE INITIALLY DEFERRED)");
        await using NodeChangeSubscription sub = await Subscribe(fixture, new NodeChangeFilter { RootNodeId = fixture.RootId });
        int inserted = 0;
        SqliteException? failure = Assert.ThrowsAsync<SqliteException>(() => fixture.Host.Services.GetRequiredService<UnitOfWorkRunner>().RunAsync(async work => {
            inserted += await fixture.Database.DBClient.NonQueryAsync(work.Transaction, "INSERT INTO feed_child(parent) VALUES(1)");
            work.RecordAuthority(keyId: long.MaxValue);
        }, serializable: false));
        Assert.That(inserted, Is.EqualTo(1));
        Assert.That(failure!.SqliteErrorCode, Is.EqualTo(19));
        Assert.That(sub.Closed, Is.True);
        await Clean(fixture, sub);
    }

    /// <summary>Checks connected keepalives perform no discovery and commits wake independently of the heartbeat.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    [Explicit("Waits for the real 15-second HTTP heartbeat; select ManualE2E explicitly for local qualification."), Category("ManualE2E")]
    public async Task NodeChanges_QuietConnectedConsumer_PerformsZeroDiscoveryReads() {
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync();
        await using NodeChangeFeedConnection stream = await Connect(fixture);
        int idleReads = fixture.Probe.Reads;
        Assert.That(idleReads, Is.GreaterThan(0));
        Assert.That(await stream.Frame(20), Is.EqualTo(":keepalive"));
        Assert.That(fixture.Probe.Reads, Is.EqualTo(idleReads));
        await fixture.MemberAsync();
        int committedReads = fixture.Probe.Reads;
        Assert.That(committedReads, Is.GreaterThan(idleReads));
        Assert.That(await stream.Frame(), Is.EqualTo("event:invalidate\ndata:{}"));
        Assert.That(fixture.Probe.Reads, Is.EqualTo(committedReads));
    }

    /// <summary>Checks the supported Pooshit streaming seam cancels and observes a pending header request.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task NodeChangesHttp_PendingHeadersCancellation_CompletesRequest() {
        NodeChangeWriteBarrier barrier = new() { BeforeHeaders = true };
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync(configureServices: services => services.AddSingleton<IStartupFilter>(barrier));
        using CancellationTokenSource cancellation = new(TimeSpan.FromSeconds(10));
        Task<NodeChangeFeedConnection> opening = NodeChangeFeedConnection.OpenAsync(fixture.Host, FeedPath(fixture.RootId), fixture.Key.PlaintextKey, cancellation.Token);
        await barrier.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await cancellation.CancelAsync();
        Assert.That(() => opening, Throws.InstanceOf<OperationCanceledException>());
        await barrier.Completed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        barrier.Release.TrySetResult();
        await using NodeChangeFeedConnection replacement = await Connect(fixture);
        await fixture.MemberAsync();
        Assert.That(await replacement.Frame(), Is.EqualTo("event:invalidate\ndata:{}"));
    }

    /// <summary>Checks a live response read is canceled and its owned request is disposed.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task NodeChangesHttp_BodyCancellation_CompletesRequest() {
        NodeChangeWriteBarrier barrier = new();
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync(configureServices: services => services.AddSingleton<IStartupFilter>(barrier));
        using CancellationTokenSource cancellation = new(TimeSpan.FromSeconds(10));
        await using (NodeChangeFeedConnection stream = await NodeChangeFeedConnection.OpenAsync(fixture.Host, FeedPath(fixture.RootId), fixture.Key.PlaintextKey, cancellation.Token)) {
            Assert.That(await stream.Frame(), Does.StartWith("event:ready\n"));
            Task<string> reading = stream.Frame();
            Assert.That(reading.IsCompleted, Is.False);
            await cancellation.CancelAsync();
            Assert.That(() => reading, Throws.InstanceOf<OperationCanceledException>());
            await barrier.Completed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    /// <summary>Checks changes committed while ready is blocked remain pending behind the first frame.</summary>
    /// <param name="postgres">Whether PostgreSQL is selected.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase(false), TestCase(true), Parallelizable]
    public async Task NodeChanges_RegisterReadyBeforeSnapshot_NoLostRelevantCommit(bool postgres) {
        NodeChangeWriteBarrier barrier = new() { Armed = true };
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync(postgres, configureServices: services => services.AddSingleton<IStartupFilter>(barrier));
        using CancellationTokenSource lifetime = new(TimeSpan.FromSeconds(10));
        Task<NodeChangeFeedConnection> opening = NodeChangeFeedConnection.OpenAsync(fixture.Host, FeedPath(fixture.RootId), fixture.Key.PlaintextKey, lifetime.Token);
        await barrier.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        long member = await fixture.MemberAsync();
        barrier.Armed = false;
        barrier.Release.SetResult();
        await using NodeChangeFeedConnection stream = await opening;
        Assert.That(await stream.Frame(), Does.StartWith("event:ready\n"));
        Assert.That(await stream.Frame(), Is.EqualTo("event:invalidate\ndata:{}"));
        NodeDetails state = await fixture.Nodes.GetNodeById(member, fixture.OwnerId, false);
        Assert.That(state.RootNodeId, Is.EqualTo(fixture.RootId));
        await fixture.Nodes.Patch(member, [Patch("/status", "during-snapshot")], fixture.OwnerId, false, default);
        Assert.That(await stream.Frame(), Is.EqualTo("event:invalidate\ndata:{}"));
    }

    /// <summary>Checks a real blocked writer neither holds the producer gate nor admits queued work after revocation.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task NodeChanges_BlockedHttpWriter_RevocationAbortsWithoutBlockingCommit() {
        NodeChangeWriteBarrier barrier = new();
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync(configureServices: services => services.AddSingleton<IStartupFilter>(barrier));
        await using NodeChangeFeedConnection stream = await Connect(fixture);
        barrier.Armed = true;
        await fixture.MemberAsync();
        await barrier.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await fixture.MemberAsync().WaitAsync(TimeSpan.FromSeconds(5));
        await fixture.Keys.UpdateApiKey(fixture.Key.Id, Patch("/enabled", false)).WaitAsync(TimeSpan.FromSeconds(5));
        try {
            Assert.That(await stream.Frame(), Is.EqualTo("<eof>"));
        } catch (IOException) {
        }
    }

    /// <summary>Checks a stalled network writer is bounded even without another producer event.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    [Explicit("Waits for the real 15-second stalled HTTP writer deadline; select ManualE2E explicitly for local qualification."), Category("ManualE2E")]
    public async Task NodeChanges_SlowHttpWriter_DisconnectsAtItsBound() {
        NodeChangeWriteBarrier barrier = new();
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync(configureServices: services => services.AddSingleton<IStartupFilter>(barrier));
        await using NodeChangeFeedConnection stream = await Connect(fixture);
        barrier.Armed = true;
        await fixture.MemberAsync();
        await barrier.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.ThrowsAsync<IOException>(async () => await stream.Frame(20));
    }

    /// <summary>Checks a hint insertion failure rolls back graph data and emits no invalidation.</summary>
    /// <param name="postgres">Whether PostgreSQL is selected.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase(false), TestCase(true), Parallelizable]
    public async Task NodeChanges_Rollback_DiscardsAttemptDeltas(bool postgres) {
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync(postgres);
        long member = await fixture.MemberAsync();
        await fixture.Nodes.RegisterHook(new NodeHook { NodeId = member, UserId = fixture.OwnerId, Tag = "rollback" }, fixture.OwnerId, false);
        await using NodeChangeSubscription sub = await Subscribe(fixture, new NodeChangeFilter { RootNodeId = fixture.RootId });
        if (postgres) {
            await fixture.Database.DBClient.NonQueryAsync("CREATE FUNCTION reject_feed_hint() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'synthetic hint failure'; END $$");
            await fixture.Database.DBClient.NonQueryAsync("CREATE TRIGGER reject_feed_hint BEFORE INSERT ON message FOR EACH ROW EXECUTE FUNCTION reject_feed_hint()");
        } else
            await fixture.Database.DBClient.NonQueryAsync("CREATE TRIGGER reject_feed_hint BEFORE INSERT ON message BEGIN SELECT RAISE(ABORT, 'synthetic hint failure'); END");
        Assert.CatchAsync(() => fixture.Nodes.Patch(member, [Patch("/status", "rejected")], fixture.OwnerId, false, default));
        Assert.That((await fixture.Nodes.GetNodeById(member, fixture.OwnerId, false)).Status, Is.Null);
        Assert.That(await fixture.Database.Load<Message>(DB.Count()).ExecuteScalarAsync<long>(), Is.Zero);
        await Clean(fixture, sub);
        Assert.That(sub.Closed, Is.False);
    }

    /// <summary>Checks PostgreSQL action and commit serialization aborts retry a fresh unit and publish once.</summary>
    /// <param name="atCommit">Whether the abort occurs during commit.</param>
    /// <param name="failures">The injected serialization failures.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase(false, 2), TestCase(true, 2), TestCase(false, 100), TestCase(true, 100), Parallelizable]
    public async Task NodeChanges_SerializationRetry_PublishConfirmedCommitOnly(bool atCommit, int failures) {
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync(true);
        long member = await fixture.MemberAsync();
        await using NodeChangeSubscription sub = await Subscribe(fixture, new NodeChangeFilter { RootNodeId = fixture.RootId });
        await fixture.Database.DBClient.NonQueryAsync("CREATE SEQUENCE feed_attempts");
        await fixture.Database.DBClient.NonQueryAsync("CREATE FUNCTION abort_feed_attempt() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN IF nextval('feed_attempts') <= " + failures + " THEN RAISE EXCEPTION USING ERRCODE = '40001', MESSAGE = 'synthetic serialization abort'; END IF; RETURN NEW; END $$");
        await fixture.Database.DBClient.NonQueryAsync(atCommit
            ? "CREATE CONSTRAINT TRIGGER abort_feed_attempt AFTER UPDATE ON node DEFERRABLE INITIALLY DEFERRED FOR EACH ROW WHEN (OLD.status IS DISTINCT FROM NEW.status) EXECUTE FUNCTION abort_feed_attempt()"
            : "CREATE TRIGGER abort_feed_attempt BEFORE UPDATE OF status ON node FOR EACH ROW EXECUTE FUNCTION abort_feed_attempt()");
        if (failures < 8) {
            await fixture.Nodes.Patch(member, [Patch("/status", "committed")], fixture.OwnerId, false, default);
            await Dirty(fixture, sub);
            await Clean(fixture, sub);
        } else {
            Assert.CatchAsync(() => fixture.Nodes.Patch(member, [Patch("/status", "rejected")], fixture.OwnerId, false, default));
            await Clean(fixture, sub);
            Assert.That(sub.Closed, Is.False);
            Assert.That((await fixture.Nodes.GetNodeById(member, fixture.OwnerId, false)).Status, Is.Null);
        }
        Assert.That(fixture.PostgresScalar<long>("SELECT last_value FROM feed_attempts"), Is.EqualTo(failures < 8 ? failures + 1 : 8));
    }

    /// <summary>Checks authority preparation does not acquire the gate while waiting for a rollback-journal writer.</summary>
    /// <param name="key">Whether key or user authority is changed.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase(false), TestCase(true), Parallelizable]
    public async Task NodeChanges_AuthorityPreparationOutsideGate_NoWriterInversion(bool key) {
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync();
        await using NodeChangeSubscription sub = await Subscribe(fixture, new NodeChangeFilter { RootNodeId = fixture.RootId });
        Task authority;
        using (Transaction transaction = fixture.Database.Transaction()) {
            await fixture.Database.Update<Node>().Set(node => node.X == 7d).Where(node => node.Id == fixture.RootId).ExecuteAsync(transaction);
            TaskCompletionSource preparing = new(TaskCreationOptions.RunContinuationsAsynchronously);
            fixture.Probe.BeforeTransaction = () => preparing.TrySetResult();
            authority = Task.Run(() => key
                ? fixture.Keys.UpdateApiKey(fixture.Key.Id, Patch("/enabled", false))
                : fixture.Users.UpdateUser(fixture.OwnerId, Patch("/enabled", false)));
            await preparing.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.That(fixture.Hub.Admit(sub), Is.True);
            Assert.That(authority.IsCompleted, Is.False);
            transaction.Commit();
        }
        await authority.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(sub.Closed, Is.True);
    }

    /// <summary>Checks unrelated principals and last-used maintenance do not cancel a live connection.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task NodeChanges_UnrelatedAuthorityAndLastUsed_DoNotClose() {
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync();
        await using NodeChangeSubscription sub = await Subscribe(fixture, new NodeChangeFilter { RootNodeId = fixture.RootId });
        await fixture.Keys.GetApiKey(fixture.Key.PlaintextKey);
        await fixture.Keys.UpdateApiKey(fixture.Key.Id, Patch("/lastUsedAt", DateTime.UtcNow));
        long other = await fixture.AddUserAsync();
        ApiKeyDetails key = await fixture.AddKeyAsync(other, ["read"]);
        await fixture.Keys.UpdateApiKey(key.Id, Patch("/enabled", false));
        await fixture.Users.UpdateUser(other, Patch("/enabled", false));
        Assert.That(sub.Closed, Is.False);
        Assert.That(fixture.Hub.Admit(sub), Is.True);
    }

    /// <summary>Checks a stream covers the writes of another process exactly where its ready frame says so.</summary>
    /// <param name="postgres">Whether PostgreSQL is selected.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase(false), TestCase(true), Parallelizable]
    public async Task NodeChanges_ProcessCoverageIsHonest(bool postgres) {
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync(postgres);
        await using NodeChangeFeedConnection stream = await Connect(fixture);
        await using NodeChangeSubscription sub = await Subscribe(fixture, new NodeChangeFilter { RootNodeId = fixture.RootId });
        NodeService externalWriter = new(fixture.Database, new EmbeddingCapability(false), new UnitOfWorkRunner(fixture.Database, new ChangeHub(), []));
        long member = (await externalWriter.CreateNode(new NodeDetails { Name = "external", RootNodeId = fixture.RootId }, fixture.OwnerId)).Id;
        Assert.That(member, Is.GreaterThan(0));
        if (postgres)
            await Dirty(fixture, sub);
        else
            await Clean(fixture, sub);
    }

    /// <summary>Checks time expiry between fresh reads and final registration cannot admit stale authority.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task NodeChanges_ExpiryBeforeGenerationCompare_NoReady() {
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync();
        await fixture.Keys.UpdateApiKey(fixture.Key.Id, Patch("/expiresAt", DateTime.UtcNow.AddSeconds(1)));
        TaskCompletionSource paused = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int once = 0;
        fixture.Probe.BeforeRead = async sql => {
            if (sql.Contains("node", StringComparison.OrdinalIgnoreCase) && Interlocked.Exchange(ref once, 1) == 0) {
                paused.SetResult();
                await release.Task;
            }
        };
        Task<NodeChangeSubscription> registering = Task.Run(() => Subscribe(fixture, new NodeChangeFilter { RootNodeId = fixture.RootId }));
        await paused.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(TimeSpan.FromSeconds(1.2));
        release.SetResult();
        Assert.ThrowsAsync<AuthenticationFailedException>(async () => await registering.WaitAsync(TimeSpan.FromSeconds(5)));
        fixture.Probe.BeforeRead = null;
    }

    /// <summary>Checks a reconnect always requests resynchronization and then sees current state.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task NodeChanges_DisconnectReconnectRequiresFullResync() {
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync();
        await using (NodeChangeFeedConnection initial = await Connect(fixture)) {
            await fixture.MemberAsync();
            Assert.That(await initial.Frame(), Is.EqualTo("event:invalidate\ndata:{}"));
        }
        long duringGap = await fixture.MemberAsync();
        await using NodeChangeFeedConnection reconnected = await Connect(fixture);
        Assert.That((await fixture.Nodes.GetNodeById(duringGap, fixture.OwnerId, false)).RootNodeId, Is.EqualTo(fixture.RootId));
        await fixture.Nodes.Patch(duringGap, [Patch("/status", "after-reconnect")], fixture.OwnerId, false, default);
        Assert.That(await reconnected.Frame(), Is.EqualTo("event:invalidate\ndata:{}"));
    }

    /// <summary>Checks physical timer segments preserve one far-future deadline and cannot rearm after revocation.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task NodeChanges_LogicalDeadlineSegment_StopsAfterRevocationAndDispose() {
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync();
        await fixture.Keys.UpdateApiKey(fixture.Key.Id, Patch("/expiresAt", DateTime.MaxValue));
        NodeChangeSubscription sub = await Subscribe(fixture, new NodeChangeFilter { RootNodeId = fixture.RootId });
        int reads = fixture.Probe.Reads;
        ChangeStreamDeadline deadline = (ChangeStreamDeadline)typeof(ChangeSubscription).GetField("deadline", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(sub)!;
        deadline.Tick();
        Assert.That(sub.ExpiresAt, Is.EqualTo(DateTime.MaxValue));
        Assert.That(sub.Closed, Is.False);
        Assert.That(fixture.Probe.Reads, Is.EqualTo(reads));
        await fixture.Keys.UpdateApiKey(fixture.Key.Id, Patch("/enabled", false));
        Assert.That(sub.Closed, Is.True);
        await sub.DisposeAsync();
        Assert.DoesNotThrow(() => deadline.Tick());
    }

    static PatchOperation Patch(string path, object value) => new() { Op = "replace", Path = path, Value = value };

    static Task<NodeChangeSubscription> Subscribe(NodeChangeFeedFixture fixture, NodeChangeFilter filter, ApiKeyDetails? key = null, long? user = null) =>
        fixture.Hub.SubscribeNodesAsync(fixture.Database, (key ?? fixture.Key).Id, user ?? fixture.OwnerId, filter, default);

    static async Task Dirty(NodeChangeFeedFixture fixture, NodeChangeSubscription subscription) {
        await fixture.SettleAsync();
        Assert.That(subscription.Reader.TryRead(out bool dirty) && dirty, Is.True);
    }

    static async Task Clean(NodeChangeFeedFixture fixture, NodeChangeSubscription subscription) {
        await fixture.SettleAsync();
        Assert.That(subscription.Reader.TryRead(out _), Is.False);
    }

    static string FeedPath(long root, QueryParameters? query = null) {
        query ??= new QueryParameters();
        query.Add("rootNodeId", root);
        return Rest.PathQuery(query, TestSetup.BaseUrl, "api", "v1", "nodechanges");
    }

    static async Task<NodeChangeFeedConnection> Connect(NodeChangeFeedFixture fixture, QueryParameters? query = null, ApiKeyDetails? key = null) {
        NodeChangeFeedConnection connection = await NodeChangeFeedConnection.OpenAsync(fixture.Host, FeedPath(fixture.RootId, query), (key ?? fixture.Key).PlaintextKey);
        Assert.That(await connection.Frame(), Is.EqualTo("event:ready\ndata:{\"version\":1,\"coverage\":\"" + fixture.Coverage + "\",\"replay\":false,\"resyncRequired\":true}"));
        return connection;
    }
}
