using System.Net;
using Microsoft.AspNetCore.Hosting;
using Backend.Models.Auth;
using Backend.Models.Users;
using Backend.Models.Nodes;
using Backend.Services.Auth;
using Backend.Services.Messages;
using Backend.Services.ChangeStreams;
using Backend.Services.Transactions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Pooshit.Http;
using Pooshit.Json;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Tokens;
using Backend.Models.Messages;
using Backend.tests.Fixtures;
using Pooshit.Http.Paths;

namespace Backend.tests.Tests;

/// <summary>Exercises committed recipient inbox changes through actual authenticated HTTP and PostgreSQL.</summary>
[TestFixture, Parallelizable]
public class MessageChangeFeedTests {
    /// <summary>Checks a committed ordinary message wakes its recipient's real open stream.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task InboxChanges_MessageCommit_WakesRealRecipient() {
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync(postgres: true);
        await using NodeChangeFeedConnection stream = await NodeChangeFeedConnection.OpenAsync(fixture.Host,
            Rest.Path(TestSetup.BaseUrl, "api", "v1", "messagechanges"), fixture.Key.PlaintextKey);
        Assert.That(await stream.Frame(), Is.EqualTo("event:ready\ndata:{\"version\":1,\"coverage\":\"postgres-database\",\"replay\":false,\"resyncRequired\":true}"));
        using HttpResponseMessage created = await fixture.HttpService().Post<MessageDetails, HttpResponseMessage>(
            Rest.Path(TestSetup.BaseUrl, "api", "messages"), new MessageDetails { RecipientId = fixture.OwnerId, Subject = "[test] inbox", Body = "private canary" }, fixture.Options());
        Assert.That(created.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await stream.Frame(), Is.EqualTo("event:invalidate\ndata:{}"));
    }

    /// <summary>Checks transactional rollback never wakes early and a later commit remains observable.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task InboxChanges_RollbackAndBootstrap_NoPhantomOrLostCommit() {
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync(postgres: true);
        await fixture.Host.Services.GetRequiredService<MessageService>().Create(fixture.OwnerId,
            new MessageDetails { RecipientId = fixture.OwnerId, Subject = "before listen", Body = "durable" });
        await fixture.SettleAsync();
        await using NodeChangeFeedConnection stream = await Open(fixture);
        Assert.That(await Count(fixture), Is.EqualTo(1));
        Task<string> pending = stream.Frame();
        using (Transaction transaction = fixture.Database.Transaction()) {
            long id = await fixture.Database.Insert<Message>().Columns(row => row.AuthorId, row => row.RecipientId, row => row.Subject, row => row.Body, row => row.CreatedAt)
                .Values(0L, fixture.OwnerId, "rolled back", "not visible", DateTime.UtcNow).ReturnID().ExecuteAsync(transaction);
            Assert.That(id, Is.GreaterThan(0));
            Assert.That(await Count(fixture), Is.EqualTo(1));
            await Task.Delay(150);
            Assert.That(pending.IsCompleted, Is.False);
            transaction.Rollback();
        }
        await fixture.Host.Services.GetRequiredService<MessageService>().Create(fixture.OwnerId,
            new MessageDetails { RecipientId = fixture.OwnerId, Subject = "committed", Body = "visible" });
        Assert.That(await pending, Is.EqualTo("event:invalidate\ndata:{}"));
        Assert.That(await Count(fixture), Is.EqualTo(2));
    }

    /// <summary>Checks a sender's outbox cannot wake another recipient's stream and deletion does wake it.</summary>
    /// <param name="postgres">Whether PostgreSQL is selected.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase(false), TestCase(true), Parallelizable]
    public async Task InboxChanges_OwnRecipientAndDelete_AllTagsNoOutboxLeak(bool postgres) {
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync(postgres);
        long other = await fixture.AddUserAsync();
        await using NodeChangeFeedConnection stream = await Open(fixture);
        Task<string> pending = stream.Frame();
        await fixture.Host.Services.GetRequiredService<MessageService>().Create(fixture.OwnerId,
            new MessageDetails { RecipientId = other, Subject = "[other] private", Body = "not this inbox" });
        await Task.Delay(150);
        Assert.That(pending.IsCompleted, Is.False);
        MessageDetails received = await fixture.Host.Services.GetRequiredService<MessageService>().Create(other,
            new MessageDetails { RecipientId = fixture.OwnerId, Subject = "[any-tag] own", Body = "private" });
        Assert.That(await pending, Is.EqualTo("event:invalidate\ndata:{}"));
        await fixture.Host.Services.GetRequiredService<MessageService>().Delete(fixture.OwnerId, false, received.Id!.Value);
        Assert.That(await stream.Frame(), Is.EqualTo("event:invalidate\ndata:{}"));
    }

    /// <summary>Checks an administrator deleting a message wakes its recipient and not the administrator.</summary>
    /// <param name="postgres">Whether PostgreSQL is selected.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase(false), TestCase(true), Parallelizable]
    public async Task InboxChanges_AdminDelete_WakesRecipientOnly(bool postgres) {
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync(postgres);
        long admin = await fixture.AddUserAsync();
        ApiKeyDetails adminKey = await fixture.AddKeyAsync(admin, ["admin"]);
        IMessageService messages = fixture.Host.Services.GetRequiredService<IMessageService>();
        MessageDetails received = await messages.Create(admin, new MessageDetails { RecipientId = fixture.OwnerId, Subject = "removed", Body = "private" });
        await fixture.SettleAsync();
        await using NodeChangeFeedConnection recipient = await Open(fixture);
        await using NodeChangeFeedConnection administrator = await Open(fixture, adminKey);
        Task<string> pending = administrator.Frame();
        await messages.Delete(admin, true, received.Id!.Value);
        Assert.That(await recipient.Frame(), Is.EqualTo("event:invalidate\ndata:{}"));
        await Task.Delay(150);
        Assert.That(pending.IsCompleted, Is.False);
    }

    /// <summary>Checks the message a node hook writes wakes its recipient without a database trigger.</summary>
    /// <param name="postgres">Whether PostgreSQL is selected.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase(false), TestCase(true), Parallelizable]
    public async Task InboxChanges_NodeHookMessage_WakesRecipient(bool postgres) {
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync(postgres);
        if (postgres)
            Assert.That(fixture.PostgresScalar<long>("SELECT count(*) FROM pg_trigger WHERE NOT tgisinternal"), Is.Zero);
        long node = await fixture.MemberAsync();
        await fixture.Nodes.RegisterHook(new NodeHook { NodeId = node, UserId = fixture.OwnerId, Tag = "private-tag" }, fixture.OwnerId, false);
        await using NodeChangeFeedConnection stream = await Open(fixture);
        await fixture.Nodes.Patch(node, [new Pooshit.AspNetCore.Services.Patches.PatchOperation { Op = "replace", Path = "/status", Value = "done" }], fixture.OwnerId, false, default);
        Assert.That(await stream.Frame(), Is.EqualTo("event:invalidate\ndata:{}"));
        Assert.That(await Count(fixture), Is.EqualTo(1));
    }

    /// <summary>Checks an insert inside a caller-supplied unit of work wakes the recipient only when that unit commits.</summary>
    /// <param name="postgres">Whether PostgreSQL is selected.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase(false), TestCase(true), Parallelizable]
    public async Task Insert_OuterUnitOfWork_WakesRecipientOnlyAtCommit(bool postgres) {
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync(postgres);
        await using NodeChangeFeedConnection stream = await Open(fixture);
        Task<string> pending = stream.Frame();
        long id = await fixture.Host.Services.GetRequiredService<UnitOfWorkRunner>().RunAsync(async work => {
            long inserted = await fixture.Host.Services.GetRequiredService<IMessageService>().Insert(fixture.OwnerId,
                new MessageDetails { RecipientId = fixture.OwnerId, Subject = "[test] outer", Body = "private" }, work);
            await Task.Delay(150);
            Assert.That(pending.IsCompleted, Is.False);
            Assert.That(await Count(fixture), Is.Zero);
            return inserted;
        }, serializable: false);
        Assert.That(id, Is.GreaterThan(0));
        Assert.That(await pending, Is.EqualTo("event:invalidate\ndata:{}"));
        Assert.That(await Count(fixture), Is.EqualTo(1));
    }

    /// <summary>Checks the inbox stream serves SQLite and names its process-local coverage.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task InboxChanges_Sqlite_ServesThisProcessCoverage() {
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync();
        await using NodeChangeFeedConnection stream = await NodeChangeFeedConnection.OpenAsync(fixture.Host, Path(), fixture.Key.PlaintextKey);
        Assert.That(await stream.Frame(), Is.EqualTo("event:ready\ndata:{\"version\":1,\"coverage\":\"this-process\",\"replay\":false,\"resyncRequired\":true}"));
        await fixture.Host.Services.GetRequiredService<MessageService>().Create(fixture.OwnerId, new MessageDetails { RecipientId = fixture.OwnerId, Subject = "sqlite", Body = "private" });
        Assert.That(await stream.Frame(), Is.EqualTo("event:invalidate\ndata:{}"));
    }

    /// <summary>Checks idle keepalives perform no authority or inbox reads and LastUsedAt does not revoke.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task InboxChanges_QuietConnected_NoBusinessDiscoveryQueries() {
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync(postgres: true);
        await using NodeChangeFeedConnection stream = await Open(fixture);
        int reads = fixture.Probe.Reads;
        Assert.That(reads, Is.GreaterThan(0));
        Assert.That(await stream.Frame(20), Is.EqualTo(":keepalive"));
        Assert.That(fixture.Probe.Reads, Is.EqualTo(reads));
        await fixture.Database.Update<ApiKey>().Set(row => row.LastUsedAt == DateTime.UtcNow).Where(row => row.Id == fixture.Key.Id).ExecuteAsync();
        await fixture.Host.Services.GetRequiredService<MessageService>().Create(fixture.OwnerId, new MessageDetails { RecipientId = fixture.OwnerId, Subject = "after quiet", Body = "private" });
        Assert.That(await stream.Frame(), Is.EqualTo("event:invalidate\ndata:{}"));
    }

    /// <summary>Checks the logical expiry deadline closes an idle connection.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task InboxChanges_Expiry_ClosesIdle() {
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync(postgres: true);
        DateTime expiry = DateTime.SpecifyKind(DateTime.UtcNow.AddSeconds(2), DateTimeKind.Unspecified);
        Assert.That(fixture.PostgresScalar<long>("UPDATE apikey SET expiresat=@expiry WHERE id=@id RETURNING id", ("expiry", expiry), ("id", fixture.Key.Id)), Is.EqualTo(fixture.Key.Id));
        ApiKey stored = await fixture.Database.Load<ApiKey>().Where(row => row.Id == fixture.Key.Id).ExecuteEntityAsync();
        Assert.That(stored.ExpiresAt, Is.EqualTo(expiry).Within(TimeSpan.FromMilliseconds(1)));
        await using NodeChangeFeedConnection stream = await Open(fixture);
        Assert.That(await stream.Frame(), Is.EqualTo("<eof>"));
    }

    /// <summary>Checks authentication and protocol boundaries fail safely before ready.</summary>
    /// <param name="scenario">The rejected request.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase("jwt"), TestCase("query"), TestCase("cursor"), Parallelizable]
    public async Task InboxChanges_RejectedRequest_NoReady(string scenario) {
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync(postgres: true);
        if (scenario == "jwt")
            await fixture.Database.Update<User>().Set(row => row.Permissions == "[\"read\"]").Where(row => row.Id == fixture.OwnerId).ExecuteAsync();
        string path = scenario == "query" ? Rest.PathQuery(new QueryParameters("recipientId", 999), TestSetup.BaseUrl, "api", "v1", "messagechanges") : Path();
        string token = scenario == "jwt" ? fixture.Host.MintToken(userId: fixture.OwnerId) : fixture.Key.PlaintextKey;
        using HttpRequestMessage request = await fixture.HttpService().CreateRequest(path, HttpMethod.Get, Options(token));
        if (scenario == "cursor")
            request.Headers.Add("Last-Event-ID", "unsupported");
        using HttpResponseMessage response = await fixture.HttpService().Send<HttpResponseMessage>(request, null);
        Assert.That(response.StatusCode, Is.EqualTo(scenario switch { "jwt" => HttpStatusCode.Unauthorized, _ => HttpStatusCode.BadRequest }));
        Assert.That(response.Content.Headers.ContentType!.MediaType, Is.Not.EqualTo("text/event-stream"));
    }

    /// <summary>Checks per-key capacity and cancellation release the actual stream slot.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task InboxChanges_CapacityAndCancellation_ReleasesSlot() {
        NodeChangeDisconnectSignal disconnected = new();
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync(postgres: true, configureServices: services => services.AddSingleton<IStartupFilter>(disconnected));
        await using NodeChangeFeedConnection first = await Open(fixture);
        NodeChangeFeedConnection second = await Open(fixture);
        using HttpResponseMessage denied = await fixture.HttpService().Get<HttpResponseMessage>(Path(), fixture.Options());
        Assert.That(denied.StatusCode, Is.EqualTo(HttpStatusCode.TooManyRequests));
        await second.DisposeAsync();
        await disconnected.Completed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await using NodeChangeFeedConnection replacement = await Open(fixture);
        await fixture.Host.Services.GetRequiredService<MessageService>().Create(fixture.OwnerId, new MessageDetails { RecipientId = fixture.OwnerId, Subject = "new slot", Body = "private" });
        Assert.That(await replacement.Frame(), Is.EqualTo("event:invalidate\ndata:{}"));
    }

    /// <summary>Checks fixed per-process capacity independently from the per-key bound.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task InboxChanges_GlobalCapacity_RejectsNinthStream() {
        NodeChangeDisconnectSignal disconnected = new();
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync(postgres: true, configureServices: services => services.AddSingleton<IStartupFilter>(disconnected));
        List<NodeChangeFeedConnection> streams = [];
        try {
            for (int index = 0; index < 4; ++index) {
                ApiKeyDetails key = await fixture.AddKeyAsync(fixture.OwnerId, ["read"]);
                streams.Add(await Open(fixture, key));
                streams.Add(await Open(fixture, key));
            }
            ApiKeyDetails ninth = await fixture.AddKeyAsync(fixture.OwnerId, ["read"]);
            using HttpResponseMessage denied = await fixture.HttpService().Get<HttpResponseMessage>(Path(), fixture.Options(ninth));
            Assert.That(denied.StatusCode, Is.EqualTo(HttpStatusCode.TooManyRequests));
        } finally {
            foreach (NodeChangeFeedConnection stream in streams)
                await stream.DisposeAsync();
        }
        await disconnected.Completed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await using NodeChangeFeedConnection replacement = await Open(fixture);
    }

    /// <summary>Checks a blocked network write cannot block a commit or a revocation.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task InboxChanges_BlockedWriter_DoesNotBlockCommitOrRevocation() {
        NodeChangeWriteBarrier barrier = new();
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync(postgres: true, configureServices: services => services.AddSingleton<IStartupFilter>(barrier));
        await using NodeChangeFeedConnection stream = await Open(fixture);
        barrier.Armed = true;
        MessageService messages = fixture.Host.Services.GetRequiredService<MessageService>();
        await messages.Create(fixture.OwnerId, new MessageDetails { RecipientId = fixture.OwnerId, Subject = "blocked", Body = "private" });
        await barrier.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await messages.Create(fixture.OwnerId, new MessageDetails { RecipientId = fixture.OwnerId, Subject = "not blocked", Body = "private" }).WaitAsync(TimeSpan.FromSeconds(2));
        Assert.That(await Count(fixture), Is.EqualTo(2));
        await fixture.Keys.DeleteApiKey(fixture.Key.Id!.Value);
        Assert.That(await stream.Frame(), Is.EqualTo("<eof>"));
    }

    /// <summary>Checks a truly stalled socket writer ends at the existing fixed transport bound.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task InboxChanges_SlowWriter_DisconnectsAtBound() {
        NodeChangeWriteBarrier barrier = new();
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync(postgres: true, configureServices: services => services.AddSingleton<IStartupFilter>(barrier));
        await using NodeChangeFeedConnection stream = await Open(fixture);
        barrier.Armed = true;
        await fixture.Host.Services.GetRequiredService<MessageService>().Create(fixture.OwnerId, new MessageDetails { RecipientId = fixture.OwnerId, Subject = "stalled", Body = "private" });
        await barrier.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try {
            Assert.That(await stream.Frame(20), Is.EqualTo("<eof>"));
        } catch (IOException) {
        }
    }

    /// <summary>Checks distinct schema/table identities cannot cross-wake the same numeric recipient.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task InboxChanges_MultiSchemaTableOid_IsolatesChannels() {
        await using InboxPostgresOwnerFixture first = new();
        await using InboxPostgresOwnerFixture second = new();
        await first.StartAsync();
        await second.StartAsync(first.Schema);
        using JwtAuthFixture one = SchemaHost(first.Entities);
        using JwtAuthFixture two = SchemaHost(second.Entities);
        ApiKeyDetails firstKey = await AddRecipient(one);
        ApiKeyDetails secondKey = await AddRecipient(two);
        Assert.That(firstKey.UserId, Is.EqualTo(secondKey.UserId));
        await using NodeChangeFeedConnection a = await NodeChangeFeedConnection.OpenAsync(one, Path(), firstKey.PlaintextKey);
        await using NodeChangeFeedConnection b = await NodeChangeFeedConnection.OpenAsync(two, Path(), secondKey.PlaintextKey);
        Assert.That(await a.Frame(), Does.StartWith("event:ready\n"));
        Assert.That(await b.Frame(), Does.StartWith("event:ready\n"));
        Task<string> pending = a.Frame();
        await Send(two, secondKey.UserId!.Value);
        Assert.That(await b.Frame(), Is.EqualTo("event:invalidate\ndata:{}"));
        await Task.Delay(150);
        Assert.That(pending.IsCompleted, Is.False);
        await Send(one, firstKey.UserId!.Value);
        Assert.That(await pending, Is.EqualTo("event:invalidate\ndata:{}"));
    }

    /// <summary>Checks real deferred serialization aborts discard message notifications and only commit wakes.</summary>
    /// <param name="exhausted">Whether all existing retry attempts are deliberately rejected.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase(false), TestCase(true), Parallelizable]
    public async Task InboxChanges_NativeSerializationRetry_PublishesCommittedAttemptOnly(bool exhausted) {
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync(postgres: true);
        long member = await fixture.MemberAsync();
        await fixture.Nodes.RegisterHook(new NodeHook { NodeId = member, UserId = fixture.OwnerId, Tag = "retry" }, fixture.OwnerId, false);
        await using NodeChangeFeedConnection stream = await Open(fixture);
        await fixture.Database.DBClient.NonQueryAsync("CREATE SEQUENCE inbox_attempts");
        string failures = exhausted ? "100" : "2";
        await fixture.Database.DBClient.NonQueryAsync("CREATE FUNCTION reject_inbox_attempt() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN IF nextval('inbox_attempts') <= " + failures + " THEN RAISE EXCEPTION USING ERRCODE='40001', MESSAGE='synthetic serialization'; END IF; RETURN NEW; END $$");
        await fixture.Database.DBClient.NonQueryAsync("CREATE CONSTRAINT TRIGGER reject_inbox_attempt AFTER UPDATE ON node DEFERRABLE INITIALLY DEFERRED FOR EACH ROW WHEN (OLD.status IS DISTINCT FROM NEW.status) EXECUTE FUNCTION reject_inbox_attempt()");
        Task<string> pending = stream.Frame();
        Task Patch() => fixture.Nodes.Patch(member, [new Pooshit.AspNetCore.Services.Patches.PatchOperation { Op = "replace", Path = "/status", Value = "changed" }], fixture.OwnerId, false, default);
        if (exhausted) {
            Assert.CatchAsync(Patch);
            Assert.That(fixture.PostgresScalar<long>("SELECT last_value FROM inbox_attempts"), Is.EqualTo(8));
            Assert.That(await Count(fixture), Is.Zero);
            Assert.That(pending.IsCompleted, Is.False);
            await fixture.Database.DBClient.NonQueryAsync("DROP TRIGGER reject_inbox_attempt ON node");
        }
        await Patch();
        Assert.That(await pending, Is.EqualTo("event:invalidate\ndata:{}"));
        Assert.That(await Count(fixture), Is.EqualTo(1));
        if (!exhausted)
            Assert.That(fixture.PostgresScalar<long>("SELECT last_value FROM inbox_attempts"), Is.EqualTo(3));
    }

    /// <summary>Checks lost HTTP confirmation does not suppress a database-committed inbox wakeup.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task InboxChanges_LostHttpConfirmation_CommittedRowStillWakes() {
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync(postgres: true, configureServices: services => services.AddSingleton<IStartupFilter, InboxAbortResponseFilter>());
        await using NodeChangeFeedConnection stream = await Open(fixture);
        Assert.CatchAsync(() => fixture.HttpService().Post<MessageDetails, HttpResponseMessage>(Rest.Path(TestSetup.BaseUrl, "api", "messages"),
            new MessageDetails { RecipientId = fixture.OwnerId, Subject = "confirmation lost", Body = "private" }, fixture.Options()));
        Assert.That(await Count(fixture), Is.EqualTo(1));
        Assert.That(await stream.Frame(), Is.EqualTo("event:invalidate\ndata:{}"));
    }

    /// <summary>Checks stream registration precedes fresh HMAC reads and queued setup changes cannot be lost.</summary>
    /// <param name="postgres">Whether PostgreSQL is selected.</param>
    /// <param name="pauseAt">The initial or ready admission authority read.</param>
    /// <param name="revoke">Whether the independently committed change rotates the key instead of inserting work.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase(false, 2, false), TestCase(false, 2, true), TestCase(false, 3, true)]
    [TestCase(true, 2, false), TestCase(true, 2, true), TestCase(true, 3, true), Parallelizable]
    public async Task InboxChanges_ListenThenFreshHmac_SetupCommitCannotEscape(bool postgres, int pauseAt, bool revoke) {
        using NodeChangeFeedFixture fixture = await NodeChangeFeedFixture.CreateAsync(postgres);
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int reads = 0;
        fixture.Probe.BeforeRead = sql => {
            if (sql.Contains("apikey", StringComparison.OrdinalIgnoreCase) && Interlocked.Increment(ref reads) == pauseAt) {
                entered.TrySetResult();
                return release.Task;
            }
            return Task.CompletedTask;
        };
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        using NodeChangeRequestHandler handler = new(fixture.Host.CreateHandler(), timeout.Token);
        IHttpService http = new HttpService(handler);
        HttpOptions options = fixture.Options();
        options.CompletionOption = HttpCompletionOption.ResponseHeadersRead;
        Task<HttpResponseMessage> opening = http.Get<HttpResponseMessage>(Path(), options);
        try {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            if (revoke) {
                byte[] changed = new byte[32];
                await fixture.Database.Update<ApiKey>().Set(row => row.KeyHash == changed).Where(row => row.Id == fixture.Key.Id).ExecuteAsync();
            } else
                await fixture.Host.Services.GetRequiredService<MessageService>().Create(fixture.OwnerId, new MessageDetails { RecipientId = fixture.OwnerId, Subject = "during setup", Body = "private" });
        } finally {
            release.TrySetResult();
        }
        using HttpResponseMessage response = await opening;
        fixture.Probe.BeforeRead = null;
        if (revoke) {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(response.Content.Headers.ContentType!.MediaType, Is.Not.EqualTo("text/event-stream"));
        } else {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            using StreamReader reader = new(await response.Content.ReadAsStreamAsync(timeout.Token));
            Assert.That(await reader.ReadLineAsync(timeout.Token), Is.EqualTo("event:ready"));
            Assert.That(await reader.ReadLineAsync(timeout.Token), Does.Contain(fixture.Coverage));
            Assert.That(await reader.ReadLineAsync(timeout.Token), Is.Empty);
            Assert.That(await reader.ReadLineAsync(timeout.Token), Is.EqualTo("event:invalidate"));
            Assert.That(await reader.ReadLineAsync(timeout.Token), Is.EqualTo("data:{}"));
        }
    }

    static async Task<NodeChangeFeedConnection> Open(NodeChangeFeedFixture fixture, ApiKeyDetails? key = null) {
        NodeChangeFeedConnection stream = await NodeChangeFeedConnection.OpenAsync(fixture.Host, Path(), (key ?? fixture.Key).PlaintextKey);
        Assert.That(await stream.Frame(), Is.EqualTo("event:ready\ndata:{\"version\":1,\"coverage\":\"" + fixture.Coverage + "\",\"replay\":false,\"resyncRequired\":true}"));
        return stream;
    }

    static JwtAuthFixture SchemaHost(IEntityManager database) => new(database, services => {
        services.RemoveAll<IHostedService>();
        services.AddHostedService<ChangeListener>();
    });

    static async Task<ApiKeyDetails> AddRecipient(JwtAuthFixture host) {
        long user = await host.EntityManager.Insert<User>().Columns(row => row.Name, row => row.Enabled, row => row.Permissions, row => row.CreatedAt)
            .Values("schema-recipient", true, "[]", DateTime.UtcNow).ReturnID().ExecuteAsync();
        return await host.Services.GetRequiredService<IApiKeyService>().CreateApiKey(new ApiKeyParameters { UserId = user, Permissions = ["read"] }, null);
    }

    static Task<MessageDetails> Send(JwtAuthFixture host, long recipient) =>
        host.Services.GetRequiredService<IMessageService>().Create(recipient, new MessageDetails { RecipientId = recipient, Subject = "schema", Body = "private" });

    static string Path() => Rest.Path(TestSetup.BaseUrl, "api", "v1", "messagechanges");

    static HttpOptions Options(string token) => new() { TokenProvider = new NodeChangeTokenProvider(token) };

    static Task<long> Count(NodeChangeFeedFixture fixture) => fixture.Database.Load<Message>(DB.Count()).ExecuteScalarAsync<long>();
}
