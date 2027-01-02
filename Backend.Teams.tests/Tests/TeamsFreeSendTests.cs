using System.Net;
using System.Text;
using Microsoft.Data.Sqlite;
using SQLitePCL;
using Backend.Models.Messages;
using Backend.Models.Teams;
using Backend.Models.Users;
using Backend.Models.Auth;
using Backend.Services.Auth;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.AspNetCore.Http;
using Pooshit.Http;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Schemas;
using Backend.tests.Fixtures;
using Pooshit.Http.Paths;
using Pooshit.Json;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Tokens;

namespace Backend.tests.Tests;

/// <summary>Exercises native proactive send authority, routes, payloads and durable outcomes.</summary>
[TestFixture, Parallelizable]
public class TeamsFreeSendTests {
    static async Task<TeamsRoutingFixture> Fixture(TeamsRoutingDatabase database) {
        await database.SetSendersAsync(database.RecipientId);
        return new(database);
    }

    static async Task Seed(TeamsRoutingFixture fixture, string type = "channel") {
        Dictionary<string, object?> activity = TeamsWebhookFixture.Activity();
        activity["conversation"] = new Dictionary<string, object> { ["id"] = "opaque;old-thread", ["conversationType"] = type };
        ((Dictionary<string, object>)activity["channelData"]!)["channel"] = new Dictionary<string, object> { ["id"] = "containing-channel" };
        using HttpResponseMessage response = await fixture.Host.Post(fixture.Host.Token(), activity);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
        Assert.That(await fixture.Database.Entities.Load<TeamsTarget>(DB.Count()).ExecuteScalarAsync<long>(), Is.EqualTo(1));
    }

    static TeamsSendRequest Request(string? id = null) => new() {
        SendId = id ?? Guid.NewGuid().ToString("D"), Target = new() { ConversationId = "opaque;old-thread" },
        Format = "markdown", Text = "**Report**\n- item\n```csharp\nvalue\n```"
    };

    static Task<HttpResponseMessage> Post(TeamsRoutingFixture fixture, TeamsSendRequest request, long? caller = null, string? token = null) =>
        fixture.Host.Send(HttpMethod.Post, Rest.Path("api/teams/messages"), token ?? fixture.UserToken(caller ?? fixture.Database.RecipientId),
            new StringContent(Json.WriteString(request), Encoding.UTF8, "application/json"));

    static Task<HttpResponseMessage> Receipt(TeamsRoutingFixture fixture, string id, long? caller = null) =>
        fixture.Host.Send(HttpMethod.Get, Rest.Path("api/teams/messages", id), fixture.UserToken(caller ?? fixture.Database.RecipientId));

    static async Task<TeamsSendReceipt> Sent(HttpResponseMessage response) {
        using (response) {
            string wire = await response.Content.ReadAsStringAsync();
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), wire);
            TeamsSendReceipt receipt = Json.Read<TeamsSendReceipt>(wire);
            Assert.That(receipt.State, Is.EqualTo("sent"));
            return receipt;
        }
    }

    static async Task Error(HttpResponseMessage response, HttpStatusCode status, string code) {
        using (response) {
            string wire = await response.Content.ReadAsStringAsync();
            Assert.That(response.StatusCode, Is.EqualTo(status), wire);
            Assert.That(Json.Read<Dictionary<string, object>>(wire)["code"], Is.EqualTo(code));
        }
    }

    /// <summary>Checks verified caller credentials select free send while verified Connector credentials remain ingress-only.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task TeamsFreeSend_SharedPostKeepsAuthenticationDomainsSeparate() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = await Fixture(database);
        await Seed(fixture);
        TeamsSendRequest request = Request();
        await Sent(await Post(fixture, request));
        Assert.That(fixture.Host.Connector.Methods, Has.Count.EqualTo(1));
        using HttpResponseMessage bot = await Post(fixture, Request(), token: fixture.Host.Token());
        Assert.That(bot.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        using HttpResponseMessage userIngress = await fixture.Host.Send(HttpMethod.Post, Rest.Path("api/teams/messages"), fixture.UserToken(database.RecipientId),
            new StringContent(Json.WriteString(TeamsWebhookFixture.Activity()), Encoding.UTF8, "application/json"));
        Assert.That(userIngress.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        using HttpResponseMessage other = await Post(fixture, Request(), database.OtherId);
        Assert.That(other.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(fixture.Host.Connector.Methods, Has.Count.EqualTo(1));
        Assert.That(await database.Entities.Load<TeamsSend>(DB.Count()).ExecuteScalarAsync<long>(), Is.EqualTo(1));
    }

    /// <summary>Checks a caller key which cannot be looked up is not answered as rejected.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task DispatchAsync_KeyLookupFails_ReturnsServiceUnavailable() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = await Fixture(database);
        ApiKeyDetails key = await fixture.Host.Services.GetRequiredService<IApiKeyService>().CreateApiKey(new() { UserId = database.RecipientId, Permissions = ["write"] }, null);
        database.Entities.DBClient.NonQuery("DROP TABLE apikey");

        await Error(await Post(fixture, Request(), token: key.PlaintextKey), HttpStatusCode.ServiceUnavailable, "authorization_unavailable");
    }

    /// <summary>Checks channel top-level and explicit thread addresses use the native containing channel routes.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task TeamsFreeSend_ChannelTopLevelAndExplicitThreadUseNativeRoutes() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = await Fixture(database);
        await Seed(fixture);
        TeamsSendRequest top = Request();
        TeamsSendReceipt first = await Sent(await Post(fixture, top));
        Assert.That(fixture.Host.Connector.Destinations.Single().AbsolutePath.TrimEnd('/'), Is.EqualTo("/emea/v3/conversations/containing-channel/activities"));
        Dictionary<string, object> wire = Json.Read<Dictionary<string, object>>(fixture.Host.Connector.Bodies.Single());
        Assert.That(wire["textFormat"], Is.EqualTo("extendedmarkdown"));
        Assert.That(wire["text"], Is.EqualTo(top.Text));
        Assert.That(wire.ContainsKey("replyToId"), Is.False);
        TeamsSendRequest thread = Request();
        thread.ThreadRootActivityId = first.OutboundActivityId;
        await Sent(await Post(fixture, thread));
        Assert.That(fixture.Host.Connector.Destinations.Last().AbsolutePath.TrimEnd('/'), Is.EqualTo("/emea/v3/conversations/containing-channel/replyChains/setup-reply"));
        Assert.That(first.Target.ConversationId, Is.EqualTo("opaque;old-thread"));
        Assert.That(first.ResolvedConversationId, Is.EqualTo("containing-channel"));
    }

    /// <summary>Checks all local preflight errors occur after a valid setup and before any Connector call or send row.</summary>
    /// <param name="scenario">The invalid input or target observation.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase("unknown"), TestCase("removed"), TestCase("unknown-install"), TestCase("missing-channel"), TestCase("body"), TestCase("mention"), TestCase("uuid"), Parallelizable]
    public async Task TeamsFreeSend_PreflightHasNoNativeCalls(string scenario) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = await Fixture(database);
        await Seed(fixture);
        TeamsSendRequest request = Request();
        HttpStatusCode status = HttpStatusCode.BadRequest;
        string code = "invalid-body";
        if (scenario == "unknown") { request.Target.ConversationId = "unknown"; status = HttpStatusCode.NotFound; code = "target-unknown"; }
        if (scenario == "removed") {
            await database.Entities.Update<TeamsTarget>().Set(row => row.Installed == false).ExecuteAsync();
            status = HttpStatusCode.Conflict; code = "bot-not-installed";
        }
        if (scenario == "unknown-install") {
            await database.Entities.Update<TeamsTarget>().Set(row => row.Installed == null).ExecuteAsync();
            status = HttpStatusCode.Conflict; code = "target-unavailable";
        }
        if (scenario == "missing-channel") {
            await database.Entities.Update<TeamsTarget>().Set(row => row.ChannelId == null).ExecuteAsync();
            status = HttpStatusCode.Conflict; code = "target-unavailable";
        }
        if (scenario == "body") request.Text = " ";
        if (scenario == "uuid") request.SendId = Guid.Empty.ToString();
        if (scenario == "mention") { request.Text = "<at>Toni</at>"; code = "mention-mismatch"; }
        await Error(await Post(fixture, request), status, code);
        Assert.That(fixture.Host.Connector.Methods, Is.Empty);
        Assert.That(await database.Entities.Load<TeamsSend>(DB.Count()).ExecuteScalarAsync<long>(), Is.Zero);
    }

    /// <summary>Checks that pooled fixture connections can prepare the receipt lookup during a concurrent commit lock.</summary>
    /// <returns>The asynchronous fixture setup and check.</returns>
    [Test, Parallelizable]
    public async Task TeamsFreeSend_BootstrapReadersKnowReceiptTableDuringWriteLock() {
        List<SqliteConnection> opened = new();
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false, opened.Add);
        string connectionString = opened[0].ConnectionString;
        foreach (SqliteConnection connection in opened)
            connection.Dispose();
        using SqliteConnection writer = new(new SqliteConnectionStringBuilder(connectionString) { Pooling = false }.ConnectionString);
        writer.Open();
        using SqliteCommand exclusive = writer.CreateCommand();
        exclusive.CommandText = "BEGIN EXCLUSIVE";
        exclusive.ExecuteNonQuery();
        List<SqliteConnection> readers = new();
        try {
            int prepared = 0;
            int missing = 0;
            for (int i = 0; i < opened.Count; ++i) {
                SqliteConnection reader = new(connectionString);
                readers.Add(reader);
                reader.Open();
                int rc = raw.sqlite3_prepare_v2(reader.Handle, "SELECT key FROM teamssend", out sqlite3_stmt statement);
                using (statement) {
                    if (rc == raw.SQLITE_ERROR && raw.sqlite3_errmsg(reader.Handle).utf8_to_string() == "no such table: teamssend")
                        ++missing;
                    else if (rc == raw.SQLITE_OK)
                        ++prepared;
                    else
                        Assert.That(rc, Is.EqualTo(raw.SQLITE_BUSY));
                }
            }
            Assert.That(missing, Is.Zero, "A pooled bootstrap reader retained a schema without the Teams receipt table.");
            Assert.That(prepared, Is.Positive);
        } finally {
            exclusive.CommandText = "ROLLBACK";
            exclusive.ExecuteNonQuery();
            foreach (SqliteConnection reader in readers)
                reader.Dispose();
        }
    }

    /// <summary>Checks saved UUIDs own one attempt and immutable request across concurrent submissions.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task TeamsFreeSend_IdempotencyConcurrencyAndReceiptOwnership() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        LogCapture capture = new();
        await database.SetSendersAsync(database.RecipientId);
        using TeamsRoutingFixture fixture = new(database,
            configureServices: services => services.AddLogging(logging => logging.AddProvider(capture)));
        await Seed(fixture);
        TeamsSendRequest request = Request();
        for (int batch = 0; batch < 2; ++batch) {
            request = Request();
            HttpResponseMessage[] responses = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => Post(fixture, request)));
            if (responses.Any(response => response.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.Conflict))) {
                (LogLevel Level, Exception? Exception, IReadOnlyDictionary<string, object?> Fields)[] errors = capture.Entries
                    .Where(entry => entry.Exception != null).ToArray();
                int attempts = fixture.Host.Connector.Methods.Count;
                string statuses = string.Join(",", responses.Select(response => (int)response.StatusCode));
                string retained = string.Join(";", errors.Select(entry => entry.Level + ":" + SafeFailure(entry.Exception!)));
                TestContext.Out.WriteLine($"unexpected-batch={batch};http={statuses};native-attempts={attempts};retained={retained}");
                try {
                    string sendId = Guid.Parse(request.SendId).ToString("D");
                    long caller = database.RecipientId;
                    List<DeliveryState> states = new();
                    using CancellationTokenSource diagnosticTimeout = new(TimeSpan.FromSeconds(2));
                    await foreach (TeamsSend saved in database.Entities.Load<TeamsSend>(row => row.State)
                        .Where(row => row.SendId == sendId && row.CallerId == caller).ExecuteEntitiesAsync().WithCancellation(diagnosticTimeout.Token))
                        states.Add(saved.State);
                    TestContext.Out.WriteLine($"diagnostic-row-count={states.Count};states={string.Join(",", states)}");
                } catch (Exception diagnosticFailure) {
                    TestContext.Out.WriteLine("diagnostic-read-failure=" + SafeFailure(diagnosticFailure));
                }
            }
            Assert.That(responses.Any(response => response.StatusCode == HttpStatusCode.OK), Is.True);
            string[] outcomes = await Task.WhenAll(responses.Select(async response => {
                Dictionary<string, object> fields = Json.Read<Dictionary<string, object>>(await response.Content.ReadAsStringAsync());
                return $"{(int)response.StatusCode}:{fields.GetValueOrDefault("code")}";
            }));
            string causes = string.Join(";", capture.Entries.Where(entry => entry.Exception != null).Select(entry =>
                $"{entry.Exception!.GetType().Name}/{entry.Exception.InnerException?.GetType().Name}"));
            Assert.That(responses.All(response => response.StatusCode is HttpStatusCode.OK or HttpStatusCode.Conflict), Is.True,
                string.Join(",", outcomes) + causes);
            foreach (HttpResponseMessage response in responses) response.Dispose();
            Assert.That(fixture.Host.Connector.Methods, Has.Count.EqualTo(batch + 1));
        }
        await database.Entities.Update<TeamsTarget>().Set(row => row.Installed == false).ExecuteAsync();
        await Sent(await Post(fixture, request));
        await Sent(await Receipt(fixture, request.SendId));
        request.Text += " changed";
        await Error(await Post(fixture, request), HttpStatusCode.Conflict, "send-conflict");
        using HttpResponseMessage other = await Receipt(fixture, request.SendId, database.OtherId);
        Assert.That(other.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(fixture.Host.Connector.Methods, Has.Count.EqualTo(2));
        Assert.That(await database.Entities.Load<TeamsSend>(DB.Count()).ExecuteScalarAsync<long>(), Is.EqualTo(2));
    }

    static string SafeFailure(Exception exception) {
        string provider = exception is Microsoft.Data.Sqlite.SqliteException sqlite
            ? $"[sqlite={sqlite.SqliteErrorCode}/{sqlite.SqliteExtendedErrorCode}]" : "";
        string frames = string.Join(",", new System.Diagnostics.StackTrace(exception, false).GetFrames()
            .Select(frame => frame.GetMethod()).Where(method => method?.DeclaringType?.Namespace is string space &&
                (space.StartsWith("Backend", StringComparison.Ordinal) || space.StartsWith("Pooshit.Ocelot", StringComparison.Ordinal) ||
                 space.StartsWith("Microsoft.Data.Sqlite", StringComparison.Ordinal) || space.StartsWith("SQLitePCL", StringComparison.Ordinal)))
            .Select(method => method!.DeclaringType!.FullName + "." + method.Name));
        IEnumerable<Exception> children = exception is AggregateException aggregate ? aggregate.InnerExceptions :
            exception.InnerException == null ? [] : [exception.InnerException];
        return exception.GetType().FullName + provider + "[methods=" + frames + "]" +
            string.Concat(children.Select(child => "->" + SafeFailure(child)));
    }

    /// <summary>Checks received 4xx codes permit explicit same-key retry, while ambiguous outcomes never replay.</summary>
    /// <param name="scenario">The upstream rejection or uncertain transport result.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase("403"), TestCase("413"), TestCase("500"), TestCase("timeout"), TestCase("missing-id"), Parallelizable]
    public async Task TeamsFreeSend_UpstreamCodesAndAmbiguousReceipt(string scenario) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = await Fixture(database);
        await Seed(fixture);
        TeamsSendRequest request = Request();
        bool responseFailure = int.TryParse(scenario, out int upstream);
        if (responseFailure) {
            fixture.Host.Connector.Status = (HttpStatusCode)upstream;
            fixture.Host.Connector.ResponseBody = "{\"error\":{\"code\":\"BotNotInConversationRoster\",\"message\":\"private-body-canary\"}}";
        } else if (scenario == "timeout") fixture.Host.Connector.CancelSend = true;
        else fixture.Host.Connector.ResponseBody = "{}";
        using HttpResponseMessage rejected = await Post(fixture, request);
        string failure = await rejected.Content.ReadAsStringAsync();
        Assert.That(rejected.StatusCode, Is.EqualTo(HttpStatusCode.BadGateway));
        Dictionary<string, object> error = Json.Read<Dictionary<string, object>>(failure);
        Assert.That(error["code"], Is.EqualTo(responseFailure ? "teams-rejected" : "send-outcome-unknown"));
        if (responseFailure) {
            Assert.That(Convert.ToInt32(error["teamsStatus"]), Is.EqualTo(upstream));
            Assert.That(error["teamsCode"], Is.EqualTo("BotNotInConversationRoster"));
        }
        Assert.That(failure, Does.Not.Contain("private-body-canary").And.Not.Contain(TeamsWebhookFixture.ServiceUrl));
        using HttpResponseMessage inspected = await Receipt(fixture, request.SendId);
        TeamsSendReceipt receipt = Json.Read<TeamsSendReceipt>(await inspected.Content.ReadAsStringAsync());
        Assert.That(receipt.State, Is.EqualTo(responseFailure && upstream < 500 ? "failed" : "unknown"));
        fixture.Host.Connector.Status = HttpStatusCode.OK;
        fixture.Host.Connector.CancelSend = false;
        fixture.Host.Connector.ResponseBody = "{\"id\":\"confirmed\"}";
        if (receipt.State == "failed") {
            await Sent(await Post(fixture, request));
            Assert.That(fixture.Host.Connector.Methods, Has.Count.EqualTo(2));
        } else {
            await Error(await Post(fixture, request), HttpStatusCode.Conflict, "send-outcome-unknown");
            Assert.That(fixture.Host.Connector.Methods, Has.Count.EqualTo(1));
        }
    }

    /// <summary>Checks personal conversations are reused or explicitly created without an initial message.</summary>
    /// <param name="existing">Whether personal ingress already established the route.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase(false), TestCase(true), Parallelizable]
    public async Task TeamsFreeSend_PersonalReuseOrNativeCreateOnce(bool existing) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = await Fixture(database);
        await Seed(fixture, existing ? "personal" : "channel");
        TeamsSendRequest request = Request();
        request.Target = new() { UserId = "sender-1" };
        TeamsSendReceipt receipt = await Sent(await Post(fixture, request));
        Assert.That(fixture.Host.Connector.Methods, Has.Count.EqualTo(existing ? 1 : 2));
        if (!existing) {
            Dictionary<string, object> create = Json.Read<Dictionary<string, object>>(fixture.Host.Connector.Bodies.First());
            Assert.That(create.ContainsKey("activity"), Is.False);
            Assert.That(fixture.Host.Connector.Destinations.First().AbsolutePath.TrimEnd('/'), Is.EqualTo("/emea/v3/conversations"));
            Assert.That(receipt.ResolvedConversationId, Is.EqualTo("setup-reply"));
        }
        TeamsSendRequest second = Request(); second.Target = new() { UserId = "sender-1" };
        await Sent(await Post(fixture, second));
        Assert.That(fixture.Host.Connector.Methods, Has.Count.EqualTo(existing ? 2 : 3));
        Assert.That(await database.Entities.Load<TeamsTarget>(DB.Count()).Where(row => row.Type == "personal").ExecuteScalarAsync<long>(), Is.EqualTo(1));
    }

    /// <summary>Checks markdown and card mentions are built at their native consuming locations.</summary>
    /// <param name="card">Whether to send an Adaptive Card.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase(false), TestCase(true), Parallelizable]
    public async Task TeamsFreeSend_MarkdownCardAndMentionWire(bool card) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = await Fixture(database);
        await Seed(fixture);
        TeamsSendRequest request = Request(); request.Text = "Hello <at>Toni</at> <at>Toni</at>";
        request.Mentions = [new() { Id = "29:toni", Name = "Toni" }];
        if (card) {
            request.Format = "adaptiveCard"; request.Text = null!;
            request.Card = new() { ["type"] = "AdaptiveCard", ["version"] = "1.6", ["body"] = new[] {
                new Dictionary<string, object> { ["type"] = "TextBlock", ["text"] = "Hello <at>Toni</at>" } },
                ["msteams"] = new Dictionary<string, object> { ["entities"] = new[] { new Dictionary<string, object> { ["type"] = "hidden" } } } };
        }
        await Sent(await Post(fixture, request));
        string body = fixture.Host.Connector.Bodies.Single();
        Dictionary<string, object> wire = Json.Read<Dictionary<string, object>>(body);
        Assert.That(body, Does.Contain("29:toni").And.Not.Contain("hidden"));
        Assert.That(wire.ContainsKey("entities"), Is.EqualTo(!card));
        Assert.That(wire.ContainsKey("attachments"), Is.EqualTo(card));
        if (card) Assert.That(body, Does.Contain("application/vnd.microsoft.card.adaptive"));
        else Assert.That(wire["textFormat"], Is.EqualTo("extendedmarkdown"));
    }

    /// <summary>A card with a null entry is stored with the digest of its payload without that entry.</summary>
    /// <returns>The asynchronous test operation.</returns>
    [Test, Parallelizable]
    public async Task SendAsync_CardWithNullEntry_StoresDigestWithoutIt() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = await Fixture(database);
        await Seed(fixture);
        TeamsSendRequest request = Request();
        request.Format = "adaptiveCard"; request.Text = null!;
        request.Card = new() { ["type"] = "AdaptiveCard", ["version"] = "1.6", ["body"] = new[] {
            new Dictionary<string, object> { ["type"] = "TextBlock", ["text"] = "card", ["color"] = null! } } };

        await Sent(await Post(fixture, request));

        Assert.That((await database.Entities.Load<TeamsSend>().ExecuteEntityAsync()).BodyHash, Is.EqualTo("78DBAEC991DD4A55B6B087C7B19110FA7CD9857936E722C96DB8D4B024748E1A"));
    }

    /// <summary>Checks the measured final native representation enforces the exact 80000-byte ceiling.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task TeamsFreeSend_FinalSerializedSizeIncludesTransportFields() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = await Fixture(database);
        await Seed(fixture);
        TeamsSendRequest initial = Request(); initial.Text = "x";
        await Sent(await Post(fixture, initial));
        int overhead = Encoding.UTF8.GetByteCount(fixture.Host.Connector.Bodies.Single()) - 1;
        TeamsSendRequest boundary = Request(); boundary.Text = new string('x', 80000 - overhead);
        await Sent(await Post(fixture, boundary));
        Assert.That(Encoding.UTF8.GetByteCount(fixture.Host.Connector.Bodies.Last()), Is.EqualTo(80000));
        TeamsSendRequest oversized = Request(); oversized.Text = boundary.Text + "x";
        await Error(await Post(fixture, oversized), HttpStatusCode.BadRequest, "invalid-body");
        Assert.That(fixture.Host.Connector.Methods, Has.Count.EqualTo(2));
    }

    /// <summary>A JSON null body on the dispatched send route is refused as an invalid body.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task TeamsFreeSend_NullBody_ReturnsInvalidBody() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = await Fixture(database);

        HttpResponseMessage response = await fixture.Host.Send(HttpMethod.Post, Rest.Path("api/teams/messages"), fixture.UserToken(database.RecipientId),
            new StringContent("null", Encoding.UTF8, "application/json"));

        await Error(response, HttpStatusCode.BadRequest, "invalid-body");
    }

    /// <summary>Checks that a listed sender with an API key identity needs current read/write authority.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task SendAsync_ListedSenderWithApiKey_RequiresCurrentAuthority() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        Assert.That(database.BridgeId, Is.EqualTo(2));
        await database.Entities.Update<User>().Set(row => row.Enabled == true, row => row.Permissions == "[\"read\",\"write\"]")
            .Where(row => row.Id == database.BridgeId).ExecuteAsync();
        await database.SetBindingAsync(database.BindingId, database.RecipientId, database.BridgeId, "teams");
        await database.SetSendersAsync(database.BridgeId);
        using TeamsRoutingFixture fixture = new(database);
        await Seed(fixture);
        ApiKeyDetails key = await fixture.Host.Services.GetRequiredService<IApiKeyService>().CreateApiKey(new ApiKeyParameters {
            UserId = database.BridgeId, Permissions = ["read", "write"]
        }, null);
        TeamsSendRequest request = Request();
        await Sent(await Post(fixture, request, token: key.PlaintextKey));
        await Sent(await Receipt(fixture, request.SendId, database.BridgeId));
        using HttpResponseMessage outside = await Post(fixture, Request());
        Assert.That(outside.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        await database.Entities.Update<User>().Set(row => row.Permissions == "[\"read\"]").Where(row => row.Id == database.BridgeId).ExecuteAsync();
        using HttpResponseMessage readOnly = await Post(fixture, Request(), database.BridgeId);
        Assert.That(readOnly.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        await Sent(await Receipt(fixture, request.SendId, database.BridgeId));
        await database.Entities.Update<User>().Set(row => row.Enabled == false).Where(row => row.Id == database.BridgeId).ExecuteAsync();
        using HttpResponseMessage disabled = await Receipt(fixture, request.SendId, database.BridgeId);
        Assert.That(disabled.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(fixture.Host.Connector.Methods, Has.Count.EqualTo(1));
    }

    /// <summary>Checks invalid card versions and unmatched mention entries never reach the native client.</summary>
    /// <param name="scenario">The invalid payload shape.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase("card-version"), TestCase("card-type"), TestCase("unused-mention"), TestCase("malformed-mention"), Parallelizable]
    public async Task TeamsFreeSend_InvalidCardAndMentionShapesRejectBeforeNativeCall(string scenario) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = await Fixture(database);
        await Seed(fixture);
        TeamsSendRequest request = Request();
        if (scenario.StartsWith("card", StringComparison.Ordinal)) {
            request.Format = "adaptiveCard"; request.Text = null!;
            request.Card = new() { ["type"] = scenario == "card-type" ? "Other" : "AdaptiveCard", ["version"] = scenario == "card-version" ? "1.7" : "1.6" };
        } else {
            request.Mentions = [new() { Id = "29:toni", Name = "Toni" }];
            if (scenario == "malformed-mention") request.Text = "<at>Toni</at";
        }
        await Error(await Post(fixture, request), HttpStatusCode.BadRequest, scenario.StartsWith("card", StringComparison.Ordinal) ? "invalid-body" : "mention-mismatch");
        Assert.That(fixture.Host.Connector.Methods, Is.Empty);
    }

    /// <summary>Checks equivalent card object key order is idempotent and repeated additive schema preserves audit/U1 state.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task TeamsFreeSend_CanonicalCardAndSchemaPreserveSingleAudit() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = await Fixture(database);
        await Seed(fixture);
        TeamsSendRequest request = Request(); request.Format = "adaptiveCard"; request.Text = null!;
        request.Card = new() { ["type"] = "AdaptiveCard", ["version"] = "1.6" };
        await Sent(await Post(fixture, request));
        request.Card = new() { ["version"] = "1.6", ["type"] = "AdaptiveCard" };
        await Sent(await Post(fixture, request));
        TeamsSend before = await database.Entities.Load<TeamsSend>().ExecuteEntityAsync();
        string message = Json.WriteString(await database.Entities.Load<Message>().ExecuteEntityAsync());
        SchemaService schemas = new(database.Entities.DBClient);
        for (int repeat = 0; repeat < 2; ++repeat) {
            using Transaction transaction = database.Entities.Transaction();
            await schemas.CreateOrUpdateSchema<TeamsSend>(transaction);
            transaction.Commit();
        }
        Assert.That(Json.WriteString(await database.Entities.Load<TeamsSend>().ExecuteEntityAsync()), Is.EqualTo(Json.WriteString(before)));
        Assert.That(Json.WriteString(await database.Entities.Load<Message>().ExecuteEntityAsync()), Is.EqualTo(message));
        Assert.That(await database.Entities.Load<TeamsSend>(DB.Count()).ExecuteScalarAsync<long>(), Is.EqualTo(1));
        Assert.That(fixture.Host.Connector.Methods, Has.Count.EqualTo(1));
        using HttpResponseMessage unknown = await Receipt(fixture, Guid.NewGuid().ToString());
        Assert.That(unknown.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }


    static async Task<(int Id, HttpStatusCode Status, string? Code)> SubmitClaim(TeamsRoutingFixture fixture,
        TeamsClaimRendezvous gate, TeamsSendRequest payload, int id) {
        using HttpRequestMessage request = await fixture.Host.Http.CreateRequest(Rest.Path(TestSetup.BaseUrl, "api/teams/messages"),
            HttpMethod.Post, new HttpOptions { TokenProvider = new NodeChangeTokenProvider(fixture.UserToken(fixture.Database.RecipientId)) });
        request.Headers.Add(TeamsClaimRendezvous.Header, id.ToString());
        request.Content = new StringContent(Json.WriteString(payload), Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await fixture.Host.Http.Send<HttpResponseMessage>(request, null);
        gate.Response(id, (int)response.StatusCode, null);
        string body = await response.Content.ReadAsStringAsync();
        string? code = null;
        try {
            object? candidate = Json.Read<Dictionary<string, object>>(body)?.GetValueOrDefault("code");
            if (candidate is string value && value.Length <= 128 && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_'))
                code = value;
        } catch (Exception exception) when (exception is FormatException or ArgumentException or InvalidOperationException) {
            code = null;
        }
        gate.Response(id, (int)response.StatusCode, code);
        return (id, response.StatusCode, code);
    }

    /// <summary>Forces three absent-read claims to collide while the winning native response remains blocked.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public Task TeamsFreeSend_ForcedAbsentReadCollision_OneClaimAndReceipt() => ForcedClaimCollision(false);

    /// <summary>Forces overlapping retries to compete for the same existing Failed row.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public Task TeamsFreeSend_ForcedFailedRetryCollision_OneClaimAndReceipt() => ForcedClaimCollision(true);

    static async Task ForcedClaimCollision(bool retryFailed) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        TeamsSendRequest payload = Request();
        using (TeamsRoutingFixture setup = await Fixture(database)) {
            await Seed(setup);
            if (retryFailed) {
                setup.Host.Connector.Status = HttpStatusCode.Forbidden;
                setup.Host.Connector.ResponseBody = "{\"error\":{\"code\":\"BotNotInConversationRoster\"}}";
                await Error(await Post(setup, payload), HttpStatusCode.BadGateway, "teams-rejected");
                Assert.That(setup.Host.Connector.Methods, Has.Count.EqualTo(1));
                Assert.That((await database.Entities.Load<TeamsSend>().ExecuteEntityAsync()).State, Is.EqualTo(DeliveryState.Failed));
            }
        }
        HttpContextAccessor contexts = new();
        IEntityManager manager = TeamsClaimRendezvous.Wrap(database.Entities, contexts, out TeamsClaimRendezvous gate);
        await database.SetSendersAsync(database.RecipientId);
        using (gate)
        using (TeamsRoutingFixture fixture = new(database,
            configureServices: services => {
                services.RemoveAll<IEntityManager>();
                services.AddSingleton(manager);
                services.RemoveAll<IHttpContextAccessor>();
                services.AddSingleton<IHttpContextAccessor>(contexts);
                services.AddLogging(logging => logging.AddProvider(gate));
            })) {
            TaskCompletionSource responseRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
            fixture.Host.Connector.ResponseBarrier = responseRelease.Task;
            gate.Arm();
            Task<(int Id, HttpStatusCode Status, string? Code)>[] requests = Enumerable.Range(1, 3)
                .Select(id => Task.Run(() => SubmitClaim(fixture, gate, payload, id))).ToArray();
            try {
                await gate.AllArrived.WaitAsync(TimeSpan.FromSeconds(6));
                Assert.That(await database.Entities.Load<TeamsSend>(DB.Count()).ExecuteScalarAsync<long>(), Is.EqualTo(retryFailed ? 1 : 0), gate.Evidence);
                if (retryFailed)
                    Assert.That((await database.Entities.Load<TeamsSend>().ExecuteEntityAsync()).State, Is.EqualTo(DeliveryState.Failed), gate.Evidence);
                Assert.That(fixture.Host.Connector.Methods, Is.Empty, gate.Evidence);
                gate.Release();
                await fixture.Host.Connector.Started.Task.WaitAsync(TimeSpan.FromSeconds(6));
                Assert.That((await database.Entities.Load<TeamsSend>().ExecuteEntityAsync()).State, Is.EqualTo(DeliveryState.Sending), gate.Evidence);
                if (retryFailed)
                    responseRelease.TrySetResult();
                List<Task<(int Id, HttpStatusCode Status, string? Code)>> pending = requests.ToList();
                List<(int Id, HttpStatusCode Status, string? Code)> outcomes = new();
                for (int index = 0; index < 2; ++index) {
                    Task<(int Id, HttpStatusCode Status, string? Code)> completed = await Task.WhenAny(pending).WaitAsync(TimeSpan.FromSeconds(6));
                    pending.Remove(completed);
                    (int Id, HttpStatusCode Status, string? Code) outcome = await completed;
                    outcomes.Add(outcome);
                    if (!retryFailed) {
                        Assert.That(outcome.Status, Is.EqualTo(HttpStatusCode.Conflict), gate.Evidence);
                        Assert.That(outcome.Code, Is.EqualTo("send-outcome-unknown"), gate.Evidence);
                    }
                }
                if (!retryFailed)
                    Assert.That(pending.Single().IsCompleted, Is.False, gate.Evidence);
                responseRelease.TrySetResult();
                outcomes.Add(await pending.Single().WaitAsync(TimeSpan.FromSeconds(6)));
                Assert.That(fixture.Host.Connector.Methods, Has.Count.EqualTo(1), gate.Evidence);
                Assert.That(outcomes.Count(outcome => outcome.Status == HttpStatusCode.OK), Is.EqualTo(1), gate.Evidence);
                Assert.That(outcomes.Count(outcome => outcome.Status == HttpStatusCode.Conflict && outcome.Code == "send-outcome-unknown"), Is.EqualTo(2), gate.Evidence);
                await Sent(await Receipt(fixture, payload.SendId));
                Assert.That(await database.Entities.Load<TeamsSend>(DB.Count()).ExecuteScalarAsync<long>(), Is.EqualTo(1), gate.Evidence);
            } finally {
                gate.Release();
                responseRelease.TrySetResult();
                try {
                    await Task.WhenAll(requests).WaitAsync(TimeSpan.FromSeconds(10));
                } finally {
                    TestContext.Out.WriteLine(gate.Evidence);
                }
            }
        }
    }

    /// <summary>Rejects a changed target for an already accepted UUID even when the exact text stays the same.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task TeamsFreeSend_SentUuidChangedTarget_ConflictsWithoutNativeCall() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = await Fixture(database);
        await Seed(fixture);
        TeamsSendRequest request = Request();
        TeamsSendReceipt original = await Sent(await Post(fixture, request));
        Assert.That(original.Target.ConversationId, Is.EqualTo("opaque;old-thread"));
        Assert.That(fixture.Host.Connector.Methods, Has.Count.EqualTo(1));
        request.Target = new() { UserId = "sender-1" };
        await Error(await Post(fixture, request), HttpStatusCode.Conflict, "send-conflict");
        TeamsSendReceipt retained = await Sent(await Receipt(fixture, request.SendId));
        Assert.That(retained.Target.ConversationId, Is.EqualTo(original.Target.ConversationId));
        Assert.That(retained.Target.UserId, Is.Null);
        Assert.That(fixture.Host.Connector.Methods, Has.Count.EqualTo(1));
        Assert.That(await database.Entities.Load<TeamsSend>(DB.Count()).ExecuteScalarAsync<long>(), Is.EqualTo(1));
    }

    /// <summary>Requires the frozen target to remain installed and qualified before a definitive failure can retry.</summary>
    /// <param name="removed">Whether membership was removed or the current bot route was disqualified.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase(true), TestCase(false), Parallelizable]
    public async Task TeamsFreeSend_FailedRetryRequiresQualifiedTarget_NoAdditionalNativeCall(bool removed) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = await Fixture(database);
        await Seed(fixture);
        TeamsSendRequest request = Request();
        fixture.Host.Connector.Status = HttpStatusCode.Forbidden;
        fixture.Host.Connector.ResponseBody = "{\"error\":{\"code\":\"BotNotInConversationRoster\"}}";
        await Error(await Post(fixture, request), HttpStatusCode.BadGateway, "teams-rejected");
        TeamsSend failed = await database.Entities.Load<TeamsSend>().ExecuteEntityAsync();
        Assert.That(failed.State, Is.EqualTo(DeliveryState.Failed));
        Assert.That(fixture.Host.Connector.Methods, Has.Count.EqualTo(1));
        if (removed)
            await database.Entities.Update<TeamsTarget>().Set(row => row.Installed == false).Where(row => row.Key == failed.TargetKey).ExecuteAsync();
        else
            await database.Entities.Update<TeamsTarget>().Set(row => row.BotAppId == "another-bot").Where(row => row.Key == failed.TargetKey).ExecuteAsync();
        fixture.Host.Connector.Status = HttpStatusCode.OK;
        fixture.Host.Connector.ResponseBody = "{\"id\":\"must-not-send\"}";
        await Error(await Post(fixture, request), HttpStatusCode.Conflict, removed ? "bot-not-installed" : "target-unavailable");
        TeamsSend retained = await database.Entities.Load<TeamsSend>().ExecuteEntityAsync();
        Assert.That(retained.State, Is.EqualTo(DeliveryState.Failed));
        Assert.That(retained.BodyHash, Is.EqualTo(failed.BodyHash));
        Assert.That(retained.AttemptStartedAt, Is.EqualTo(failed.AttemptStartedAt));
        Assert.That(fixture.Host.Connector.Methods, Has.Count.EqualTo(1));
        Assert.That(await database.Entities.Load<TeamsSend>(DB.Count()).ExecuteScalarAsync<long>(), Is.EqualTo(1));
    }


    /// <summary>Reuses one canonical UUID receipt when only its hexadecimal letter case changes.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task TeamsFreeSend_SameUuidUppercaseReplay_ReusesReceiptWithoutNativeCall() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = await Fixture(database);
        await Seed(fixture);
        TeamsSendRequest request = Request("a0b1c2d3-e4f5-4678-9012-a0b1c2d3e4f5");
        TeamsSendReceipt first = await Sent(await Post(fixture, request));
        Assert.That(fixture.Host.Connector.Methods, Has.Count.EqualTo(1));
        string saved = Json.WriteString(await database.Entities.Load<TeamsSend>().ExecuteEntityAsync());
        request.SendId = request.SendId.ToUpperInvariant();
        TeamsSendReceipt replay = await Sent(await Post(fixture, request));
        Assert.That(replay.SendId, Is.EqualTo(first.SendId));
        Assert.That(replay.OutboundActivityId, Is.EqualTo(first.OutboundActivityId));
        Assert.That(Json.WriteString(await database.Entities.Load<TeamsSend>().ExecuteEntityAsync()), Is.EqualTo(saved));
        TeamsSendReceipt inspected = await Sent(await Receipt(fixture, request.SendId));
        Assert.That(inspected.SendId, Is.EqualTo(first.SendId));
        Assert.That(fixture.Host.Connector.Methods, Has.Count.EqualTo(1));
        request.Text += " changed";
        await Error(await Post(fixture, request), HttpStatusCode.Conflict, "send-conflict");
        Assert.That(fixture.Host.Connector.Methods, Has.Count.EqualTo(1));
        Assert.That(await database.Entities.Load<TeamsSend>(DB.Count()).ExecuteScalarAsync<long>(), Is.EqualTo(1));
    }

}
