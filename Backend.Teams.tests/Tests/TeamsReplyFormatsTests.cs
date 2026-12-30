using System.Net;
using System.Text;
using Backend.Models.Messages;
using Backend.Models.Teams;
using Backend.tests.Fixtures;
using Pooshit.Http.Paths;
using Pooshit.Json;
using Pooshit.Ocelot.Tokens;

namespace Backend.tests.Tests;

/// <summary>Qualifies formatted replies through authenticated HTTP and the native Connector wire.</summary>
[TestFixture, Parallelizable]
public class TeamsReplyFormatsTests {
    static async Task<long> Receive(TeamsRoutingFixture fixture) {
        using HttpResponseMessage inbound = await fixture.Host.Post(fixture.Host.Token(), TeamsWebhookFixture.Activity());
        Assert.That(inbound.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        return (await fixture.Database.Entities.Load<Message>().ExecuteEntityAsync()).Id;
    }

    static Task<HttpResponseMessage> Post(TeamsRoutingFixture fixture, long id, bool plural, MessageReplyBody body, Guid key,
        long? caller = null) {
        MessageReplyBody payload = plural ? new MessageReplyRequest {
            ReplyId = key.ToString("D"), Body = body.Body, Format = body.Format, Card = body.Card, Mentions = body.Mentions
        } : body;
        return fixture.Host.Send(HttpMethod.Post, Rest.Path("api/messages", id, plural ? "replies" : "reply"),
            fixture.UserToken(caller ?? fixture.Database.RecipientId), new StringContent(Json.WriteString(payload), Encoding.UTF8, "application/json"));
    }

    static Dictionary<string, object> Card(string text = "card text") => new() {
        ["type"] = "AdaptiveCard", ["version"] = "1.6", ["body"] = new object[] {
            new Dictionary<string, object> { ["type"] = "TextBlock", ["text"] = text },
            new Dictionary<string, object> { ["type"] = "FactSet", ["facts"] = new object[] {
                new Dictionary<string, object> { ["title"] = "Status", ["value"] = "ready" } } },
            new Dictionary<string, object> { ["type"] = "ColumnSet", ["columns"] = new object[] {
                new Dictionary<string, object> { ["type"] = "Column", ["items"] = new object[] {
                    new Dictionary<string, object> { ["type"] = "TextBlock", ["text"] = "column" } } } } }
        }
    };

    /// <summary>Checks native markdown, mentions and immutable original addressing on both reply resources.</summary>
    /// <param name="plural">Whether to use an independent UUID reply.</param>
    /// <returns>The asynchronous test operation.</returns>
    [TestCase(false), TestCase(true), Parallelizable]
    public async Task Markdown_UsesNativeExtendedMarkdownAndOriginalAuthority(bool plural) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        long id = await Receive(fixture);
        Guid key = Guid.NewGuid();
        MessageReplyBody request = new() { Body = "Hello <at>Toni</at>\n```csharp\nreturn 1;\n```", Format = "markdown",
            Mentions = [new MessageMention { Id = "supplied-user", Name = "Toni" }] };
        using HttpResponseMessage denied = await Post(fixture, id, plural, request, key, database.OtherId);
        Assert.That(denied.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        using HttpResponseMessage first = await Post(fixture, id, plural, request, key);
        Assert.That(first.StatusCode, Is.EqualTo(HttpStatusCode.OK), await first.Content.ReadAsStringAsync());
        using HttpResponseMessage repeat = await Post(fixture, id, plural, request, key);
        Assert.That(repeat.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(fixture.Host.Connector.Bodies, Has.Count.EqualTo(1));
        Dictionary<string, object> wire = Json.Read<Dictionary<string, object>>(fixture.Host.Connector.Bodies.Single());
        Assert.That(wire["text"], Is.EqualTo(request.Body));
        Assert.That(wire["textFormat"], Is.EqualTo("extendedmarkdown"));
        Assert.That(wire["replyToId"], Is.EqualTo("activity-1"));
        Assert.That(((Dictionary<string, object>)wire["recipient"])["id"], Is.EqualTo("sender-1"));
        Assert.That(((Dictionary<string, object>)wire["from"])["id"], Is.EqualTo("28:" + TeamsWebhookFixture.ClientId));
        Assert.That(Json.WriteString(wire["entities"]), Does.Contain("supplied-user"));
        Assert.That(fixture.Host.Connector.Destinations.Single().AbsoluteUri, Does.Contain("conversation-1"));
        string receipt = await first.Content.ReadAsStringAsync();
        Assert.That(receipt, Does.Not.Contain("serviceUrl").And.Not.Contain("supplied-user").And.Not.Contain("return 1"));
    }

    /// <summary>Checks card-only replies preserve nested native content and card-scoped mention entities.</summary>
    /// <param name="plural">Whether to use an independent UUID reply.</param>
    /// <returns>The asynchronous test operation.</returns>
    [TestCase(false), TestCase(true), Parallelizable]
    public async Task CardOnly_UsesOneNativeAttachmentAndCanonicalObjectOrder(bool plural) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        long id = await Receive(fixture);
        Guid key = Guid.NewGuid();
        MessageReplyBody request = new() { Format = "adaptiveCard", Card = Card("Hi <at>Toni</at>"),
            Mentions = [new MessageMention { Id = "user-card", Name = "Toni" }] };
        using HttpResponseMessage first = await Post(fixture, id, plural, request, key);
        Assert.That(first.StatusCode, Is.EqualTo(HttpStatusCode.OK), await first.Content.ReadAsStringAsync());
        request.Card = request.Card.Reverse().ToDictionary(pair => pair.Key, pair => pair.Value);
        using HttpResponseMessage same = await Post(fixture, id, plural, request, key);
        Assert.That(same.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(fixture.Host.Connector.Bodies, Has.Count.EqualTo(1));
        Dictionary<string, object> wire = Json.Read<Dictionary<string, object>>(fixture.Host.Connector.Bodies.Single());
        Assert.That(wire.ContainsKey("entities"), Is.False);
        string attachments = Json.WriteString(wire["attachments"]);
        Assert.That(attachments, Does.Contain("application/vnd.microsoft.card.adaptive").And.Contain("FactSet").And.Contain("ColumnSet").And.Contain("msteams").And.Contain("user-card"));
        request.Card = Card("changed content"); request.Mentions = null;
        using HttpResponseMessage conflict = await Post(fixture, id, plural, request, key);
        Assert.That(conflict.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
    }

    /// <summary>Checks formatted payload changes cannot replace any UUID state.</summary>
    /// <param name="state">The stored lifecycle state.</param>
    /// <returns>The asynchronous test operation.</returns>
    [TestCase(DeliveryState.Pending), TestCase(DeliveryState.Failed), TestCase(DeliveryState.Sending), TestCase(DeliveryState.Unknown), TestCase(DeliveryState.Sent), Parallelizable]
    public async Task FormattedUuid_BindsPayloadInEveryState(DeliveryState state) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        long id = await Receive(fixture); Guid key = Guid.NewGuid();
        MessageReplyBody request = new() { Body = "same", Format = "markdown", Mentions = [] };
        using HttpResponseMessage first = await Post(fixture, id, true, request, key);
        Assert.That(first.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        string saved = key.ToString("D");
        await database.Entities.Update<TeamsMessageReply>().Set(row => row.State == state).Where(row => row.ReplyId == saved).ExecuteAsync();
        request.Mentions = null;
        using HttpResponseMessage changed = await Post(fixture, id, true, request, key);
        Assert.That(changed.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        Assert.That(fixture.Host.Connector.Bodies, Has.Count.EqualTo(1));
    }

    /// <summary>Checks each meaningful payload component independently identifies an accepted logical reply.</summary>
    /// <param name="changedField">The single payload component changed under the same saved UUID.</param>
    /// <returns>The asynchronous test operation.</returns>
    [TestCase("body"), TestCase("card"), TestCase("mention-id"), Parallelizable]
    public async Task FormattedUuid_ChangedSinglePayloadFieldConflicts(string changedField) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        long id = await Receive(fixture); Guid key = Guid.NewGuid();
        MessageReplyBody original = changedField switch {
            "card" => new() { Format = "adaptiveCard", Card = Card("original card") },
            "mention-id" => new() { Format = "markdown", Body = "Hello <at>Toni</at>",
                Mentions = [new MessageMention { Id = "29:one", Name = "Toni" }] },
            _ => new() { Format = "markdown", Body = "original body" }
        };
        using HttpResponseMessage first = await Post(fixture, id, true, original, key);
        Assert.That(first.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        MessageReplyBody changed = new() { Format = original.Format, Body = original.Body,
            Card = original.Card, Mentions = original.Mentions };
        if (changedField == "body") changed.Body = "changed body";
        if (changedField == "card") changed.Card = Card("changed card");
        if (changedField == "mention-id") changed.Mentions = [new MessageMention { Id = "29:two", Name = "Toni" }];
        using HttpResponseMessage conflict = await Post(fixture, id, true, changed, key);
        Assert.That(conflict.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        using HttpResponseMessage repeat = await Post(fixture, id, true, original, key);
        Assert.That(repeat.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await repeat.Content.ReadAsStringAsync(), Is.EqualTo(await first.Content.ReadAsStringAsync()));
        Assert.That(fixture.Host.Connector.Methods, Has.Count.EqualTo(1));
    }

    /// <summary>Checks an explicit empty mention list selects the default formatted markdown mode.</summary>
    /// <returns>The asynchronous test operation.</returns>
    [Test, Parallelizable]
    public async Task EmptyMentionsWithoutFormat_SelectsNativeExtendedMarkdown() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        long id = await Receive(fixture);
        using HttpResponseMessage accepted = await Post(fixture, id, false,
            new() { Body = "format by empty mentions", Mentions = [] }, Guid.NewGuid());
        Assert.That(accepted.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Dictionary<string, object> wire = Json.Read<Dictionary<string, object>>(fixture.Host.Connector.Bodies.Single());
        Assert.That(wire.GetValueOrDefault("textFormat"), Is.EqualTo("extendedmarkdown"));
        Assert.That(wire.GetValueOrDefault("text"), Is.EqualTo("format by empty mentions"));
        Assert.That(fixture.Host.Connector.Methods, Has.Count.EqualTo(1));
    }

    /// <summary>Checks null new fields retain the old wire, text limit and body hash domain.</summary>
    /// <param name="plural">Whether to use an independent UUID reply.</param>
    /// <returns>The asynchronous test operation.</returns>
    [TestCase(false), TestCase(true), Parallelizable]
    public async Task LegacyNullFields_RetainWireAndDistinctHash(bool plural) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        long id = await Receive(fixture); Guid key = Guid.NewGuid();
        using HttpResponseMessage tooLarge = await Post(fixture, id, plural, new() { Body = new string('x', 16385) }, key);
        Assert.That(tooLarge.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        MessageReplyBody request = new() { Body = new string('x', 16384) };
        using HttpResponseMessage first = await Post(fixture, id, plural, request, key);
        Assert.That(first.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Dictionary<string, object> wire = Json.Read<Dictionary<string, object>>(fixture.Host.Connector.Bodies.Single());
        Assert.That(wire.ContainsKey("textFormat") || wire.ContainsKey("entities") || wire.ContainsKey("attachments"), Is.False);
        request.Format = "markdown";
        using HttpResponseMessage alias = await Post(fixture, id, plural, request, key);
        Assert.That(alias.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        Assert.That(fixture.Host.Connector.Bodies, Has.Count.EqualTo(1));
    }

    /// <summary>Checks final addressing participates in the serialized limit before a claim.</summary>
    /// <param name="plural">Whether to use an independent UUID reply.</param>
    /// <returns>The asynchronous test operation.</returns>
    [TestCase(false), TestCase(true), Parallelizable]
    public async Task FinalAddressedSize_IsBoundedBeforeClaim(bool plural) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        long id = await Receive(fixture); Guid key = Guid.NewGuid();
        MessageReplyBody request = new() { Format = "markdown", Body = "x" };
        using HttpResponseMessage measured = await Post(fixture, id, plural, request, key);
        Assert.That(measured.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        int overhead = Encoding.UTF8.GetByteCount(fixture.Host.Connector.Bodies.Single()) - 1;
        Dictionary<string, object?> activity = TeamsWebhookFixture.Activity(); activity["id"] = "size-boundary";
        using HttpResponseMessage next = await fixture.Host.Post(fixture.Host.Token(), activity);
        long second = (await database.Entities.Load<Message>().Where(row => row.Id != id).ExecuteEntityAsync()).Id;
        request.Body = new string('x', 80001 - overhead);
        using HttpResponseMessage rejected = await Post(fixture, second, plural, request, Guid.NewGuid());
        Assert.That(rejected.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(fixture.Host.Connector.Bodies, Has.Count.EqualTo(1));
        TeamsMessageOrigin origin = await database.Entities.Load<TeamsMessageOrigin>().Where(row => row.MessageId == second).ExecuteEntityAsync();
        Assert.That(origin.ReplyState, Is.EqualTo(DeliveryState.Pending));
        request.Body = new string('x', 80000 - overhead - ("size-boundary".Length - "activity-1".Length));
        using HttpResponseMessage accepted = await Post(fixture, second, plural, request, Guid.NewGuid());
        Assert.That(accepted.StatusCode, Is.EqualTo(HttpStatusCode.OK), await accepted.Content.ReadAsStringAsync());
        Assert.That(Encoding.UTF8.GetByteCount(fixture.Host.Connector.Bodies.Last()), Is.EqualTo(80000));
    }

    /// <summary>Checks invalid shapes and mentions fail before durable claims or native calls.</summary>
    /// <param name="scenario">The malformed payload.</param>
    /// <returns>The asynchronous test operation.</returns>
    [TestCase("format"), TestCase("version"), TestCase("card-body"), TestCase("mention"), Parallelizable]
    public async Task InvalidFormattedPayload_LeavesOriginPending(string scenario) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        long id = await Receive(fixture);
        MessageReplyBody request = scenario switch {
            "format" => new() { Body = "text", Format = "html" },
            "version" => new() { Format = "adaptiveCard", Card = Card() },
            "card-body" => new() { Format = "adaptiveCard", Card = Card(), Body = "not allowed" },
            _ => new() { Format = "markdown", Body = "<at>Missing</at>" }
        };
        if (scenario == "version") request.Card["version"] = "1.7";
        using HttpResponseMessage rejected = await Post(fixture, id, true, request, Guid.NewGuid());
        Assert.That(rejected.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(fixture.Host.Connector.Bodies, Is.Empty);
        Assert.That(await database.Entities.Load<TeamsMessageReply>().ExecuteEntityAsync(), Is.Null);
        Assert.That((await database.Entities.Load<TeamsMessageOrigin>().ExecuteEntityAsync()).ReplyState, Is.EqualTo(DeliveryState.Pending));
    }

    /// <summary>Checks persisted pre-format receipts retain the exact historical body digest.</summary>
    /// <param name="plural">Whether the stored receipt is a logical UUID reply.</param>
    /// <returns>The asynchronous test operation.</returns>
    [TestCase(false), TestCase(true), Parallelizable]
    public async Task PreFormatSavedReceipt_RemainsReadableAndIdempotent(bool plural) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        long id = await Receive(fixture); Guid key = Guid.NewGuid();
        string digest = "F89F76030FDB0CF9843601491D256E6269B0AAA28B21FC45269BF17B87717DBB";
        if (plural)
            await database.Entities.Insert<TeamsMessageReply>().Columns(row => row.MessageId, row => row.ReplyId,
                row => row.BodyHash, row => row.State, row => row.OutboundActivityId)
                .Values(id, key.ToString("D"), digest, DeliveryState.Sent, "pre-format-receipt").ExecuteAsync();
        else
            await database.Entities.Update<TeamsMessageOrigin>().Set(row => row.ReplyState == DeliveryState.Sent,
                row => row.ReplyBodyHash == digest, row => row.OutboundActivityId == "pre-format-receipt").ExecuteAsync();
        using HttpResponseMessage same = await Post(fixture, id, plural, new() { Body = "legacy reply" }, key);
        Assert.That(same.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await same.Content.ReadAsStringAsync(), Does.Contain("pre-format-receipt"));
        Assert.That(fixture.Host.Connector.Methods, Is.Empty);
    }

    /// <summary>A formatted reply is stored with the digest of its payload without null entries.</summary>
    /// <returns>The asynchronous test operation.</returns>
    [Test, Parallelizable]
    public async Task ReplyAsync_CardAndMentionsAbsent_StoresDigestWithoutNullEntries() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        long id = await Receive(fixture);

        using HttpResponseMessage sent = await Post(fixture, id, true, new() { Body = "first", Format = "markdown" }, Guid.NewGuid());

        Assert.That(sent.StatusCode, Is.EqualTo(HttpStatusCode.OK), await sent.Content.ReadAsStringAsync());
        Assert.That((await database.Entities.Load<TeamsMessageReply>().ExecuteEntityAsync()).BodyHash,
            Is.EqualTo("107939084A3BF042A186EB2DF1EA0E68FDDBB20F50F2D3E138FBA2490E1851FA"));
    }

    /// <summary>Checks definitive failures permit only the existing singular replacement policy.</summary>
    /// <param name="plural">Whether the key must remain immutable after a rejection.</param>
    /// <returns>The asynchronous test operation.</returns>
    [TestCase(false), TestCase(true), Parallelizable]
    public async Task FailedFormattedReply_PreservesReplacementAndSamePayloadRetry(bool plural) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        long id = await Receive(fixture); Guid key = Guid.NewGuid();
        MessageReplyBody first = new() { Body = "first", Format = "markdown" };
        fixture.Host.Connector.Status = HttpStatusCode.RequestEntityTooLarge;
        fixture.Host.Connector.ResponseBody = "{\"error\":{\"code\":\"MessageSizeTooBig\",\"message\":\"private native message\"}}";
        using HttpResponseMessage failed = await Post(fixture, id, plural, first, key);
        Assert.That(failed.StatusCode, Is.EqualTo(HttpStatusCode.BadGateway));
        string error = await failed.Content.ReadAsStringAsync();
        Assert.That(error, Does.Contain("413").And.Contain("MessageSizeTooBig").And.Not.Contain("private native message"));
        fixture.Host.Connector.Status = HttpStatusCode.OK;
        fixture.Host.Connector.ResponseBody = "{\"id\":\"formatted-confirmation\"}";
        using HttpResponseMessage replacement = await Post(fixture, id, plural, new() { Format = "adaptiveCard", Card = Card() }, key);
        Assert.That(replacement.StatusCode, Is.EqualTo(plural ? HttpStatusCode.Conflict : HttpStatusCode.OK));
        if (plural) {
            using HttpResponseMessage retry = await Post(fixture, id, true, first, key);
            Assert.That(retry.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        }
        Assert.That(fixture.Host.Connector.Methods, Has.Count.EqualTo(2));
    }

    /// <summary>Checks uncertain formatted attempts never replay on either public reply resource.</summary>
    /// <param name="plural">Whether to use a saved UUID.</param>
    /// <param name="failure">The uncertain native result.</param>
    /// <returns>The asynchronous test operation.</returns>
    [TestCase(false, "server"), TestCase(true, "server"), TestCase(false, "missing"), TestCase(true, "cancel"), Parallelizable]
    public async Task UncertainFormattedReply_NeverReplays(bool plural, string failure) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        long id = await Receive(fixture); Guid key = Guid.NewGuid();
        if (failure == "server") fixture.Host.Connector.Status = HttpStatusCode.ServiceUnavailable;
        if (failure == "missing") fixture.Host.Connector.ResponseBody = "{}";
        if (failure == "cancel") fixture.Host.Connector.CancelSend = true;
        MessageReplyBody request = new() { Body = "uncertain", Format = "markdown" };
        using HttpResponseMessage first = await Post(fixture, id, plural, request, key);
        Assert.That(first.StatusCode, Is.EqualTo(HttpStatusCode.BadGateway));
        using HttpResponseMessage repeat = await Post(fixture, id, plural, request, key);
        Assert.That(repeat.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        Assert.That(fixture.Host.Connector.Methods, Has.Count.EqualTo(1));
    }

    /// <summary>Checks formatted contenders cannot bypass the existing claim while a native send is pending.</summary>
    /// <param name="plural">Whether to use an independent UUID claim.</param>
    /// <returns>The asynchronous test operation.</returns>
    [TestCase(false), TestCase(true), Parallelizable]
    public async Task FormattedConcurrentAttempt_UsesExistingSingleSendClaim(bool plural) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        using TeamsRoutingFixture independent = new(database);
        long id = await Receive(fixture); Guid key = Guid.NewGuid();
        MessageReplyBody request = new() { Format = "markdown", Body = "same formatted candidate" };
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Host.Connector.ResponseBarrier = release.Task;
        Task<HttpResponseMessage> first = Post(fixture, id, plural, request, key);
        try {
            await fixture.Host.Connector.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            using HttpResponseMessage contender = await Post(independent, id, plural, request, key);
            Assert.That(contender.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        } finally { release.TrySetResult(); }
        using HttpResponseMessage accepted = await first;
        Assert.That(accepted.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(fixture.Host.Connector.Methods, Has.Count.EqualTo(1));
        Assert.That(independent.Host.Connector.Methods, Is.Empty);
    }

    /// <summary>Checks consumption, graph rebinding and expiry preserve original recipient authority for formatted replies.</summary>
    /// <param name="plural">Whether to use an independent UUID reply.</param>
    /// <returns>The asynchronous test operation.</returns>
    [TestCase(false), TestCase(true), Parallelizable]
    public async Task FormattedAfterConsumption_UsesOriginalOriginUntilExpiry(bool plural) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        long id = await Receive(fixture); Guid key = Guid.NewGuid();
        using HttpResponseMessage consumed = await fixture.Host.Send(HttpMethod.Delete, Rest.Path("api/messages", id), fixture.UserToken(database.RecipientId));
        Assert.That(consumed.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        await database.SetBindingAsync(database.BindingId, database.RecipientId, database.OtherId, "rebound");
        using TeamsRoutingFixture rebound = new(database);
        MessageReplyBody request = new() { Format = "adaptiveCard", Card = Card() };
        using HttpResponseMessage denied = await Post(rebound, id, plural, request, key, database.OtherId);
        Assert.That(denied.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        using HttpResponseMessage accepted = await Post(rebound, id, plural, request, key);
        Assert.That(accepted.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        long? past = DateTimeOffset.UtcNow.AddSeconds(-1).ToUnixTimeSeconds();
        await database.Entities.Update<TeamsMessageOrigin>().Set(row => row.ExpiresAt == past).ExecuteAsync();
        using HttpResponseMessage expired = await Post(rebound, id, plural, request, Guid.NewGuid());
        Assert.That(expired.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(rebound.Host.Connector.Methods, Has.Count.EqualTo(1));
    }

}
