using System.Net;
using System.Security.Cryptography;
using System.Text;
using Backend.Models.Messages;
using Backend.Models.Teams;
using Backend.Models.Users;
using Backend.Services.Teams;
using Backend.Services.Transactions;
using Backend.tests.Fixtures;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Identity.Abstractions;
using Moq;
using Pooshit.Json;
using Pooshit.Http.Paths;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Tokens;

namespace Backend.tests.Tests;

/// <summary>Native signed Startup file staging, consent and Connector boundaries with synthetic providers.</summary>
[TestFixture, Parallelizable]
public sealed class TeamsFileSendTests {
    static readonly byte[] Bytes = Encoding.UTF8.GetBytes("%PDF binary\0 ß Markdown\n");

    const string UploadUrl = "https://tenant.sharepoint.com/a%2Fb?tempauth=exact%2B%2F%3D&x=%2520";

    static MessageFileDescriptor Descriptor(byte[]? bytes = null) => new() { Name = "report.pdf", ContentType = "application/pdf", Size = (bytes ?? Bytes).Length,
        Sha256 = Convert.ToHexString(SHA256.HashData(bytes ?? Bytes)).ToLowerInvariant() };

    static async Task<TeamsRoutingFixture> Fixture(TeamsRoutingDatabase db, TeamsAttachmentSourceHandler? source = null) {
        await db.SetSendersAsync(db.RecipientId);
        return new(db, configureServices: services =>
            services.Configure<HttpClientFactoryOptions>("TeamsFileUpload", options => options.HttpMessageHandlerBuilderActions.Add(builder => builder.PrimaryHandler = source ?? new TeamsAttachmentSourceHandler())));
    }

    static ITeamsFileTransferService Service(TeamsRoutingFixture fixture) => fixture.Host.Services.GetRequiredService<ITeamsFileTransferService>();

    static async Task<long> Seed(TeamsRoutingFixture fixture, string type = "personal") {
        Dictionary<string, object?> wire = TeamsWebhookFixture.Activity();
        wire["conversation"] = new Dictionary<string, object> { ["id"] = "personal-1", ["conversationType"] = type };
        using HttpResponseMessage response = await fixture.Host.PostBody(fixture.Host.Token(), new StringContent(Json.WriteString(wire), Encoding.UTF8, "application/json"));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
        return (await fixture.Database.Entities.Load<TeamsMessageOrigin>().ExecuteEntityAsync()).MessageId;
    }

    static Task<HttpResponseMessage> Stage(TeamsRoutingFixture fixture, Guid id, long message = 0, byte[]? bytes = null,
        MessageFileDescriptor? descriptor = null, long? caller = null, bool extra = false) {
        MultipartFormDataContent form = new();
        form.Add(new StringContent(Json.WriteString(descriptor ?? Descriptor()), Encoding.UTF8, "application/json"), "metadata");
        form.Add(new ByteArrayContent(bytes ?? Bytes), "file", "ignored-native-name");
        if (extra) form.Add(new StringContent("extra"), "unexpected");
        return fixture.Host.Send(HttpMethod.Put, message == 0 ? Rest.Path("api/teams/messages", id.ToString("D"), "file") : Rest.Path("api/messages", message, "replies", id.ToString("D"), "file"),
            fixture.UserToken(caller ?? fixture.Database.RecipientId), form);
    }

    static TeamsSendRequest Request(Guid id) => new() { SendId = id.ToString("D"), Target = new() { ConversationId = "personal-1" }, Format = "file", File = Descriptor(), Text = "exact report" };

    static Task<HttpResponseMessage> Send(TeamsRoutingFixture fixture, TeamsSendRequest request) => fixture.Host.Send(HttpMethod.Post, "api/teams/messages", fixture.UserToken(fixture.Database.RecipientId),
        new StringContent(Json.WriteString(request), Encoding.UTF8, "application/json"));

    static async Task<TeamsSendReceipt> Receipt(TeamsRoutingFixture fixture, Guid id) => await fixture.Host.Services.GetRequiredService<ITeamsSendService>().GetSendAsync(fixture.Database.RecipientId, id);

    static string Context(TeamsRoutingFixture fixture) {
        Dictionary<string, object> wire = Json.Read<Dictionary<string, object>>(fixture.Host.Connector.Bodies.Last());
        var attachment = ((IEnumerable<object>)wire["attachments"]).Cast<Dictionary<string, object>>().Single();
        object context = ((Dictionary<string, object>)attachment["content"])["acceptContext"];
        return context is Dictionary<string, object> fields ? (string)fields["correlation"] : (string)context;
    }

    static Dictionary<string, object?> Consent(string context, string action = "accept", string? actor = null, string? replyTo = null) {
        Dictionary<string, object?> wire = TeamsWebhookFixture.Activity();
        wire["type"] = "invoke"; wire["id"] = Guid.NewGuid().ToString("D"); wire["name"] = "fileConsent/invoke";
        wire["conversation"] = new Dictionary<string, object> { ["id"] = "personal-1", ["conversationType"] = "personal" };
        if (actor != null) ((Dictionary<string, object>)wire["from"]!)["id"] = actor;
        if (replyTo != null) wire["replyToId"] = replyTo;
        wire["value"] = new Dictionary<string, object> { ["action"] = action, ["type"] = "fileUpload", ["context"] = new Dictionary<string, object> { ["correlation"] = context },
            ["uploadInfo"] = new Dictionary<string, object> { ["uploadUrl"] = UploadUrl, ["contentUrl"] = "https://tenant.sharepoint.com/docs/renamed.pdf", ["uniqueId"] = "provider-file", ["name"] = "renamed.pdf", ["fileType"] = "pdf" } };
        return wire;
    }

    static Task<HttpResponseMessage> Callback(TeamsRoutingFixture fixture, Dictionary<string, object?> wire) => fixture.Host.PostBody(fixture.Host.Token(), new StringContent(Json.WriteString(wire), Encoding.UTF8, "application/json"));

    static async Task Ok(HttpResponseMessage response) { using (response) Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync()); }

    static async Task Start(TeamsRoutingFixture fixture, Guid id) { await Seed(fixture); await Ok(await Stage(fixture, id)); await Ok(await Send(fixture, Request(id))); }

    /// <summary>Only the final file-info confirmation makes a file Sent; upload preserves exact bytes and tokenless wire.</summary>
    /// <returns>The asynchronous boundary check.</returns>
    [Test]
    public async Task PersonalPdfConsentUploadsExactBytesThenFinalInfoOnly() {
        using TeamsRoutingDatabase db = await TeamsRoutingDatabase.CreateAsync(false);
        byte[]? uploaded = null; string? range = null; string? mime = null; long? length = null;
        using TeamsAttachmentSourceHandler provider = new() { Respond = async (request, ct) => {
            Assert.That(request.Headers.Authorization, Is.Null);
            uploaded = await request.Content!.ReadAsByteArrayAsync(ct); range = request.Content.Headers.ContentRange!.ToString();
            mime = request.Content.Headers.ContentType!.MediaType; length = request.Content.Headers.ContentLength;
            return new HttpResponseMessage(HttpStatusCode.Created);
        } };
        using TeamsRoutingFixture fixture = await Fixture(db, provider);
        Guid id = Guid.NewGuid(); await Start(fixture, id);
        Assert.That((await Receipt(fixture, id)).State, Is.EqualTo("pending"));
        Assert.That(fixture.Host.Connector.Bodies, Is.Empty);
        Assert.That(await Service(fixture).ProcessFileTransferAsync(default), Is.True);
        TeamsSendReceipt prompt = await Receipt(fixture, id);
        string context = Context(fixture);
        Assert.Multiple(() => { Assert.That(prompt.State, Is.EqualTo("pending")); Assert.That(prompt.OutboundActivityId, Is.Null);
            Assert.That(prompt.File.Stage, Is.EqualTo("awaiting-consent")); Assert.That(prompt.File.ConsentCardActivityId, Is.EqualTo("setup-reply")); Assert.That(context.Length, Is.EqualTo(43)); });
        string card = fixture.Host.Connector.Bodies.Single();
        Assert.That(card, Does.Contain("application/vnd.microsoft.teams.card.file.consent").And.Contain("sizeInBytes").And.Contain("report.pdf"));
        await Ok(await Callback(fixture, Consent(context)));
        Assert.That(provider.Requests, Is.Empty);
        Assert.That((await Receipt(fixture, id)).File.Stage, Is.EqualTo("accepted-upload-pending"));
        await Service(fixture).ProcessFileTransferAsync(default);
        Assert.Multiple(() => { Assert.That(uploaded, Is.EqualTo(Bytes)); Assert.That(length, Is.EqualTo(Bytes.Length)); Assert.That(mime, Is.EqualTo("application/octet-stream"));
            Assert.That(range, Is.EqualTo($"bytes 0-{Bytes.Length-1}/{Bytes.Length}")); Assert.That(provider.Requests.Single(), Is.EqualTo((UploadUrl, false))); });
        TeamsSendReceipt upload = await Receipt(fixture, id);
        Assert.That(upload.State, Is.EqualTo("pending")); Assert.That(upload.File.UploadConfirmed, Is.True);
        await Service(fixture).ProcessFileTransferAsync(default);
        TeamsSendReceipt final = await Receipt(fixture, id);
        Assert.Multiple(() => { Assert.That(final.State, Is.EqualTo("sent")); Assert.That(final.File.Stage, Is.EqualTo("completed"));
            Assert.That(final.File.FinalActivityId, Is.EqualTo("setup-reply")); Assert.That(fixture.Host.Connector.Bodies, Has.Count.EqualTo(2));
            Assert.That(fixture.Host.Connector.Bodies.Last(), Does.Contain("application/vnd.microsoft.teams.card.file.info").And.Contain("renamed.pdf").And.Contain("provider-file")); });
        await Ok(await Callback(fixture, Consent(context)));
        await Ok(await Send(fixture, Request(id)));
        Assert.That(await Service(fixture).ProcessFileTransferAsync(default), Is.False);
        Assert.That(await db.Entities.Load<TeamsFileChunk>(DB.Count()).ExecuteScalarAsync<long>(), Is.Zero);
        string safe = Json.WriteString(final);
        Assert.That(safe, Does.Not.Contain("tempauth").And.Not.Contain(context).And.Not.Contain("sharepoint"));
    }

    /// <summary>An authenticated native object echo resolves the existing private proof and commits the same decision.</summary>
    /// <returns>The asynchronous boundary check.</returns>
    [Test]
    public async Task ObjectConsentEchoUsesExistingProofAndAuthorityChecks() {
        using TeamsRoutingDatabase db = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = await Fixture(db);
        Guid id = Guid.NewGuid();
        await Start(fixture, id);
        await Service(fixture).ProcessFileTransferAsync(default);
        string proof = Context(fixture);
        Dictionary<string, object?> callback = Consent(proof);
        ((Dictionary<string, object>)callback["value"]!)["context"] = new Dictionary<string, object> { ["correlation"] = proof };
        Assert.That(fixture.Host.Connector.Bodies, Has.Count.EqualTo(1));
        using HttpResponseMessage response = await Callback(fixture, callback);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await Receipt(fixture, id)).File.Stage, Is.EqualTo("accepted-upload-pending"));
        Assert.That(fixture.Host.Connector.Bodies, Has.Count.EqualTo(1));
    }

    /// <summary>New consent cards freeze identical singleton objects around the existing private proof.</summary>
    /// <returns>The asynchronous boundary check.</returns>
    [Test]
    public async Task ConsentContextsUseSameSingletonOpaqueCorrelationObject() {
        using TeamsRoutingDatabase db = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = await Fixture(db);
        Guid id = Guid.NewGuid();
        await Start(fixture, id);
        TeamsFileTransfer row = await db.Entities.Load<TeamsFileTransfer>().ExecuteEntityAsync();
        TeamsFileData saved = Json.Read<TeamsFileData>(row.Data);
        string frozenPayload = saved.ConsentPayload;
        string frozenHash = saved.ConsentPayloadHash;
        await Service(fixture).ProcessFileTransferAsync(default);
        Assert.That(fixture.Host.Connector.Bodies, Has.Count.EqualTo(1));
        Dictionary<string, object> wire = Json.Read<Dictionary<string, object>>(fixture.Host.Connector.Bodies.Single());
        Dictionary<string, object> attachment = ((IEnumerable<object>)wire["attachments"]).Cast<Dictionary<string, object>>().Single();
        Dictionary<string, object> card = (Dictionary<string, object>)attachment["content"];
        foreach (string key in new[] { "acceptContext", "declineContext" }) {
            Assert.That(card[key], Is.TypeOf<Dictionary<string, object>>());
            Dictionary<string, object> envelope = (Dictionary<string, object>)card[key];
            Assert.That(envelope.Keys, Is.EqualTo(new[] { "correlation" }));
            Assert.That(envelope["correlation"], Is.EqualTo(saved.Context));
        }
        Assert.That(saved.Context, Has.Length.EqualTo(43));
        Assert.That(attachment["contentType"], Is.EqualTo("application/vnd.microsoft.teams.card.file.consent"));
        Assert.That(attachment["name"], Is.EqualTo(saved.File.Name));
        saved = Json.Read<TeamsFileData>((await db.Entities.Load<TeamsFileTransfer>().ExecuteEntityAsync()).Data);
        Assert.That(saved.ConsentPayload, Is.EqualTo(frozenPayload));
        Assert.That(saved.ConsentPayloadHash, Is.EqualTo(frozenHash));
        Assert.That(Json.WriteString(await Receipt(fixture, id)), Does.Not.Contain(saved.Context));
    }

    /// <summary>Already frozen scalar cards retain their payload and accept legacy or object echoes without replay after cleanup.</summary>
    /// <returns>The asynchronous boundary check.</returns>
    [Test]
    public async Task LegacyScalarConsentEchoRemainsHandled() {
        using TeamsRoutingDatabase db = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = await Fixture(db);
        Guid id = Guid.NewGuid();
        await Start(fixture, id);
        TeamsFileTransfer row = await db.Entities.Load<TeamsFileTransfer>().ExecuteEntityAsync();
        TeamsFileData data = Json.Read<TeamsFileData>(row.Data);
        data.ConsentPayload = Json.WriteString(new Dictionary<string, object> {
            ["description"] = data.Description, ["sizeInBytes"] = data.File.Size,
            ["acceptContext"] = data.Context, ["declineContext"] = data.Context
        });
        Microsoft.Teams.Apps.MessageActivityInput native = new() {
            Recipient = new Microsoft.Teams.Core.Schema.ChannelAccount { Id = data.ActorId },
            Attachments = [new Microsoft.Teams.Apps.Schema.TeamsAttachment {
                Name = data.File.Name,
                ContentType = new Microsoft.Teams.Apps.Schema.AttachmentContentType("application/vnd.microsoft.teams.card.file.consent"),
                Content = new System.Text.Json.Nodes.JsonObject {
                    ["description"] = data.Description, ["sizeInBytes"] = data.File.Size,
                    ["acceptContext"] = data.Context, ["declineContext"] = data.Context
                }
            }]
        };
        native.Properties["from"] = new Microsoft.Teams.Core.Schema.ChannelAccount { Id = data.Route.BotId };
        using MemoryStream hashInput = new();
        using (BinaryWriter writer = new(hashInput, Encoding.UTF8, true)) writer.Write(native.ToJson());
        data.ConsentPayloadHash = Convert.ToHexString(SHA256.HashData(hashInput.ToArray()));
        string frozenPayload = data.ConsentPayload;
        string frozenHash = data.ConsentPayloadHash;
        await db.Entities.Update<TeamsFileTransfer>().Set(value => value.Data == Json.WriteString(data)).Where(value => value.Key == row.Key).ExecuteAsync();
        await Service(fixture).ProcessFileTransferAsync(default);
        Assert.That((await Receipt(fixture, id)).File.Stage, Is.EqualTo("awaiting-consent"));
        Assert.That(Context(fixture), Is.EqualTo(data.Context));
        Dictionary<string, object?> legacy = Consent(data.Context);
        ((Dictionary<string, object>)legacy["value"]!)["context"] = data.Context;
        await Ok(await Callback(fixture, legacy));
        TeamsFileData accepted = Json.Read<TeamsFileData>((await db.Entities.Load<TeamsFileTransfer>().ExecuteEntityAsync()).Data);
        Assert.That(accepted.ConsentPayload, Is.EqualTo(frozenPayload));
        Assert.That(accepted.ConsentPayloadHash, Is.EqualTo(frozenHash));
        Assert.That((await Receipt(fixture, id)).File.Stage, Is.EqualTo("accepted-upload-pending"));
        await Service(fixture).ProcessFileTransferAsync(default);
        await Service(fixture).ProcessFileTransferAsync(default);
        Assert.That((await Receipt(fixture, id)).State, Is.EqualTo("sent"));
        Assert.That(Json.Read<TeamsFileData>((await db.Entities.Load<TeamsFileTransfer>().ExecuteEntityAsync()).Data).ConsentPayload, Is.Null);
        await Ok(await Callback(fixture, legacy));
        await Ok(await Callback(fixture, Consent(data.Context, "decline")));
        Assert.That(await Service(fixture).ProcessFileTransferAsync(default), Is.False);
        Assert.That(fixture.Host.Connector.Bodies, Has.Count.EqualTo(2));
    }

    /// <summary>Neither supported echo form can restart a consent send with an unknown outcome.</summary>
    /// <param name="legacy">Whether the callback uses the legacy scalar proof.</param>
    /// <returns>The asynchronous boundary check.</returns>
    [TestCase(false), TestCase(true)]
    public async Task ObjectConsentDuplicateConflictAndUnknownNeverReplay(bool legacy) {
        using TeamsRoutingDatabase db = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsAttachmentSourceHandler provider = new();
        using TeamsRoutingFixture fixture = await Fixture(db, provider);
        Guid id = Guid.NewGuid();
        await Start(fixture, id);
        fixture.Host.Connector.CancelSend = true;
        await Service(fixture).ProcessFileTransferAsync(default);
        Assert.That(fixture.Host.Connector.Bodies, Has.Count.EqualTo(1));
        Assert.That((await Receipt(fixture, id)).State, Is.EqualTo("unknown"));
        string proof = Context(fixture);
        fixture.Host.Connector.CancelSend = false;
        Dictionary<string, object?> callback = Consent(proof);
        if (legacy) ((Dictionary<string, object>)callback["value"]!)["context"] = proof;
        await Ok(await Callback(fixture, callback));
        await Ok(await Callback(fixture, callback));
        Dictionary<string, object?> conflict = Consent(proof, "decline");
        if (legacy) ((Dictionary<string, object>)conflict["value"]!)["context"] = proof;
        await Ok(await Callback(fixture, conflict));
        await Ok(await Send(fixture, Request(id)));
        Assert.That((await Receipt(fixture, id)).State, Is.EqualTo("unknown"));
        Assert.That(await Service(fixture).ProcessFileTransferAsync(default), Is.False);
        Assert.That(fixture.Host.Connector.Bodies, Has.Count.EqualTo(1));
        Assert.That(provider.Requests, Is.Empty);
    }

    /// <summary>Safe observations, receipts and logs omit either supported encoding of the private proof.</summary>
    /// <param name="legacy">Whether the callback uses the legacy scalar proof.</param>
    /// <returns>The asynchronous boundary check.</returns>
    [TestCase(false), TestCase(true)]
    public async Task ConsentContextProofIsOmittedFromSafeObservations(bool legacy) {
        using TeamsRoutingDatabase db = await TeamsRoutingDatabase.CreateAsync(false);
        using LogCapture logs = new();
        await db.SetSendersAsync(db.RecipientId);
        using TeamsRoutingFixture fixture = new(db,
            configureServices: services => services.AddLogging(builder => builder.AddProvider(logs)));
        Guid id = Guid.NewGuid();
        await Start(fixture, id);
        await Service(fixture).ProcessFileTransferAsync(default);
        string proof = Context(fixture);
        Dictionary<string, object?> callback = Consent(proof);
        if (legacy) ((Dictionary<string, object>)callback["value"]!)["context"] = proof;
        await Ok(await Callback(fixture, callback));
        List<TeamsActivityObservation> observations = new();
        await foreach (TeamsActivityObservation item in db.Entities.Load<TeamsActivityObservation>().ExecuteEntitiesAsync()) observations.Add(item);
        TeamsActivityObservation received = observations.Single(item => Encoding.UTF8.GetString(item.RawActivity).Contains("fileConsent/invoke"));
        Assert.That(Encoding.UTF8.GetString(received.RawActivity), Does.Contain(proof));
        TeamsActivityDetails safe = await fixture.Host.Services.GetRequiredService<ITeamsActivityService>().GetActivityAsync(db.RecipientId, received.MessageId);
        Assert.That(safe.Omissions.Any(item => item.Path == "/value/context"), Is.True);
        Assert.That(Json.WriteString(safe), Does.Not.Contain(proof));
        Assert.That(Json.WriteString(await Receipt(fixture, id)), Does.Not.Contain(proof));
        Assert.That(string.Join("\n", logs.Messages), Does.Not.Contain(proof));
    }

    /// <summary>Malformed raw context encodings cannot decide or trigger a native operation.</summary>
    /// <param name="defect">The malformed representation.</param>
    /// <returns>The asynchronous boundary check.</returns>
    [TestCase("missing"), TestCase("extra"), TestCase("case"), TestCase("number"), TestCase("null"), TestCase("nested"),
        TestCase("short"), TestCase("long"), TestCase("array"), TestCase("absent"), TestCase("context-null"), TestCase("scalar-short"), TestCase("duplicate"), TestCase("escaped-duplicate"), TestCase("duplicate-context"), TestCase("altered")]
    public async Task MalformedObjectConsentContextDoesNotDecideOrWrite(string defect) {
        using TeamsRoutingDatabase db = await TeamsRoutingDatabase.CreateAsync(false);
        using LogCapture logs = new();
        await db.SetSendersAsync(db.RecipientId);
        using TeamsRoutingFixture fixture = new(db,
            configureServices: services => services.AddLogging(builder => builder.AddProvider(logs)));
        Guid id = Guid.NewGuid();
        await Start(fixture, id);
        await Service(fixture).ProcessFileTransferAsync(default);
        string proof = Context(fixture);
        Dictionary<string, object?> callback = Consent(proof);
        Dictionary<string, object> value = (Dictionary<string, object>)callback["value"]!;
        value["context"] = defect switch {
            "missing" => new Dictionary<string, object>(),
            "extra" => new Dictionary<string, object> { ["correlation"] = proof, ["extra"] = proof },
            "case" => new Dictionary<string, object> { ["Correlation"] = proof },
            "number" => new Dictionary<string, object> { ["correlation"] = 43 },
            "null" => new Dictionary<string, object> { ["correlation"] = null! },
            "nested" => new Dictionary<string, object> { ["correlation"] = new Dictionary<string, object> { ["correlation"] = proof } },
            "short" => new Dictionary<string, object> { ["correlation"] = proof[..42] },
            "long" => new Dictionary<string, object> { ["correlation"] = proof + "x" },
            "array" => new object[] { proof },
            "context-null" => null!,
            "scalar-short" => proof[..42],
            "altered" => new Dictionary<string, object> { ["correlation"] = new string(proof[0] == 'a' ? 'b' : 'a', 43) },
            _ => value["context"]
        };
        if (defect == "absent") value.Remove("context");
        string raw = Json.WriteString(callback);
        if (defect is "duplicate" or "escaped-duplicate" or "duplicate-context") {
            string encoded = Json.WriteString(proof);
            string singleton = Json.WriteString(new Dictionary<string, object> { ["correlation"] = proof });
            Assert.That(raw, Does.Contain(singleton));
            string duplicate = defect == "duplicate-context" ? singleton + ",\"context\":" + singleton :
                "{\"correlation\":" + encoded + ",\"" + (defect == "escaped-duplicate" ? "correlatio\\u006e" : "correlation") + "\":" + encoded + "}";
            raw = raw.Replace(singleton, duplicate, StringComparison.Ordinal);
        }
        Assert.That(raw, Does.Contain("fileConsent/invoke"));
        using HttpResponseMessage response = await fixture.Host.PostBody(fixture.Host.Token(), new StringContent(raw, Encoding.UTF8, "application/json"));
        Assert.That(response.StatusCode, Is.EqualTo(defect == "altered" ? HttpStatusCode.NotFound : HttpStatusCode.BadRequest));
        Assert.That((await Receipt(fixture, id)).File.Stage, Is.EqualTo("awaiting-consent"));
        Assert.That(await Service(fixture).ProcessFileTransferAsync(default), Is.False);
        Assert.That(fixture.Host.Connector.Bodies, Has.Count.EqualTo(1));
        Assert.That(string.Join("\n", logs.Messages), Does.Not.Contain(proof));
    }

    /// <summary>Malformed raw JSON accepted by preliminary decoding returns a safe invalid-body outcome without a decision.</summary>
    /// <param name="defect">The malformed JSON input.</param>
    /// <returns>The asynchronous boundary check.</returns>
    [TestCase("trailing"), TestCase("truncated"), TestCase("numeric-space")]
    public async Task MalformedConsentJsonReturnsBadRequest(string defect) {
        using TeamsRoutingDatabase db = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = await Fixture(db);
        Guid id = Guid.NewGuid();
        await Start(fixture, id);
        await Service(fixture).ProcessFileTransferAsync(default);
        Dictionary<string, object?> callback = Consent(Context(fixture));
        callback["malformed"] = 12;
        string raw = Json.WriteString(callback);
        raw = defect == "trailing" ? raw + " true" : defect == "truncated" ? raw[..^1] : raw.Replace("\"malformed\":12", "\"malformed\":1 2", StringComparison.Ordinal);
        Assert.That(raw, Is.Not.EqualTo(Json.WriteString(callback)));
        using HttpResponseMessage response = await fixture.Host.PostBody(fixture.Host.Token(), new StringContent(raw, Encoding.UTF8, "application/json"));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That((await Receipt(fixture, id)).File.Stage, Is.EqualTo("awaiting-consent"));
        Assert.That(await Service(fixture).ProcessFileTransferAsync(default), Is.False);
        Assert.That(fixture.Host.Connector.Bodies, Has.Count.EqualTo(1));
    }

    /// <summary>Wrong actor or prompt cannot use context as authority; decline and its duplicates never upload or reprompt.</summary>
    /// <returns>The asynchronous boundary check.</returns>
    [Test]
    public async Task DeclineActorAndPromptBindingArePinned() {
        using TeamsRoutingDatabase db = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsAttachmentSourceHandler provider = new(); using TeamsRoutingFixture fixture = await Fixture(db, provider);
        Guid id = Guid.NewGuid(); await Start(fixture, id); await Service(fixture).ProcessFileTransferAsync(default);
        string context = Context(fixture);
        using HttpResponseMessage wrong = await Callback(fixture, Consent(context, actor: "other")); Assert.That(wrong.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        using HttpResponseMessage prompt = await Callback(fixture, Consent(context, replyTo: "wrong")); Assert.That(prompt.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        await Ok(await Callback(fixture, Consent(context, "decline")));
        await Ok(await Callback(fixture, Consent(context, "accept")));
        Assert.That((await Receipt(fixture, id)).File.Stage, Is.EqualTo("declined"));
        await Ok(await Send(fixture, Request(id)));
        Assert.That(await Service(fixture).ProcessFileTransferAsync(default), Is.False);
        Assert.That(provider.Requests, Is.Empty); Assert.That(fixture.Host.Connector.Bodies, Has.Count.EqualTo(1));
        Assert.That(await db.Entities.Load<TeamsFileChunk>(DB.Count()).ExecuteScalarAsync<long>(), Is.Zero);
    }

    /// <summary>An allowed sender without write permission cannot stage a free-send file.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test, Parallelizable]
    public async Task Stage_AllowedSenderWithoutWritePermission_Returns403() {
        using TeamsRoutingDatabase db = await TeamsRoutingDatabase.CreateAsync(false); using TeamsRoutingFixture fixture = await Fixture(db);
        await Ok(await Stage(fixture, Guid.NewGuid()));
        string read = Json.WriteString(new[] { "read" });
        await db.Entities.Update<User>().Set(user => user.Permissions == read).Where(user => user.Id == db.RecipientId).ExecuteAsync();

        using HttpResponseMessage denied = await Stage(fixture, Guid.NewGuid());

        Assert.That(denied.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), await denied.Content.ReadAsStringAsync());
    }

    /// <summary>Only verified bytes publish; changed metadata, bytes, multipart count and UUID formats are rejected.</summary>
    /// <param name="defect">The synthetic case variant.</param>
    /// <returns>The asynchronous boundary check.</returns>
    [TestCase("hash"), TestCase("length"), TestCase("extra"), TestCase("name"), TestCase("limit")]
    public async Task InvalidStageNeverPublishes(string defect) {
        using TeamsRoutingDatabase db = await TeamsRoutingDatabase.CreateAsync(false); using TeamsRoutingFixture fixture = await Fixture(db);
        MessageFileDescriptor descriptor = Descriptor();
        if (defect == "hash") descriptor.Sha256 = new string('0',64);
        if (defect == "length") descriptor.Size++;
        if (defect == "name") descriptor.Name = "../report.pdf";
        if (defect == "limit") descriptor.Size = TeamsFileTransferService.MaxFileSendBytes + 1;
        using HttpResponseMessage response = await Stage(fixture, Guid.NewGuid(), descriptor: descriptor, extra: defect == "extra");
        Assert.That(response.StatusCode, Is.EqualTo(defect == "limit" ? HttpStatusCode.RequestEntityTooLarge : HttpStatusCode.BadRequest), await response.Content.ReadAsStringAsync());
        Assert.That(await db.Entities.Load<TeamsFileChunk>(DB.Count()).ExecuteScalarAsync<long>(), Is.Zero);
        Assert.That(fixture.Host.Connector.Bodies, Is.Empty);
    }

    /// <summary>Recipient ownership precedes body reads and shared UUIDs cannot change file or payload kind.</summary>
    /// <returns>The asynchronous boundary check.</returns>
    [Test]
    public async Task FileStagesAreOwnerUuidAndDescriptorScoped() {
        using TeamsRoutingDatabase db = await TeamsRoutingDatabase.CreateAsync(false); using TeamsRoutingFixture fixture = await Fixture(db);
        Guid id = Guid.NewGuid(); await Seed(fixture); await Ok(await Stage(fixture, id)); await Ok(await Stage(fixture, id));
        using HttpResponseMessage other = await Stage(fixture, id, caller: db.OtherId); Assert.That(other.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        MessageFileDescriptor changed = Descriptor(); changed.Name = "other.pdf";
        using HttpResponseMessage conflict = await Stage(fixture, id, descriptor: changed); Assert.That(conflict.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        TeamsSendRequest text = Request(id); text.Format = "markdown"; text.File = null;
        using HttpResponseMessage kind = await Send(fixture, text); Assert.That(kind.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        await Ok(await Send(fixture, Request(id)));
        TeamsSendRequest changedRequest = Request(id); changedRequest.Text = "changed";
        using HttpResponseMessage description = await Send(fixture, changedRequest); Assert.That(description.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        Assert.That(fixture.Host.Connector.Bodies, Is.Empty);
    }

    /// <summary>Group file preflight produces no native write.</summary>
    /// <param name="type">The synthetic case variant.</param>
    /// <returns>The asynchronous boundary check.</returns>
    [TestCase("groupChat"), TestCase("channel")]
    public async Task GroupFileIsUnsupportedBeforeNativeEffects(string type) {
        using TeamsRoutingDatabase db = await TeamsRoutingDatabase.CreateAsync(false); using TeamsRoutingFixture fixture = await Fixture(db);
        Guid id = Guid.NewGuid(); await Seed(fixture, type); await Ok(await Stage(fixture, id));
        using HttpResponseMessage send = await Send(fixture, Request(id)); Assert.That(send.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), await send.Content.ReadAsStringAsync());
        Assert.That(fixture.Host.Connector.Bodies, Is.Empty);
    }

    /// <summary>Upload redirects, incomplete202 and network uncertainty freeze Unknown with no replay.</summary>
    /// <param name="status">The synthetic case variant.</param>
    /// <returns>The asynchronous boundary check.</returns>
    [TestCase(302), TestCase(202), TestCase(500)]
    public async Task UploadNonconfirmationNeverResends(int status) {
        using TeamsRoutingDatabase db = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsAttachmentSourceHandler provider = new() { Respond = (_, _) => {
            HttpResponseMessage response = new((HttpStatusCode)status);
            response.Headers.Location = new Uri("https://other.invalid/write?tempauth=redirect-private");
            return Task.FromResult(response);
        } };
        using TeamsRoutingFixture fixture = await Fixture(db, provider); Guid id = Guid.NewGuid(); await Start(fixture, id);
        await Service(fixture).ProcessFileTransferAsync(default); string context = Context(fixture);
        await Ok(await Callback(fixture, Consent(context))); await Service(fixture).ProcessFileTransferAsync(default);
        Assert.That((await Receipt(fixture, id)).State, Is.EqualTo("unknown"));
        await Ok(await Callback(fixture, Consent(context))); await Ok(await Send(fixture, Request(id)));
        Assert.That(await Service(fixture).ProcessFileTransferAsync(default), Is.False);
        Assert.That(provider.Requests, Has.Count.EqualTo(1)); Assert.That(fixture.Host.Connector.Bodies, Has.Count.EqualTo(1));
    }

    /// <summary>Early callbacks wait for the confirmed prompt and are never applied to an uncertain consent write.</summary>
    /// <param name="uncertain">The synthetic case variant.</param>
    /// <returns>The asynchronous boundary check.</returns>
    [TestCase(false), TestCase(true)]
    public async Task EarlyCallbackRequiresConfirmedPrompt(bool uncertain) {
        using TeamsRoutingDatabase db = await TeamsRoutingDatabase.CreateAsync(false); using TeamsRoutingFixture fixture = await Fixture(db);
        Guid id = Guid.NewGuid(); await Start(fixture, id);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Host.Connector.ResponseBarrier = release.Task;
        Task<bool> send = Service(fixture).ProcessFileTransferAsync(default);
        await fixture.Host.Connector.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        string context = Context(fixture); await Ok(await Callback(fixture, Consent(context)));
        Assert.That((await Receipt(fixture, id)).File.Stage, Is.EqualTo("consent-sending"));
        fixture.Host.Connector.CancelSend = uncertain; release.SetResult(); await send;
        Assert.That((await Receipt(fixture, id)).File.Stage, Is.EqualTo(uncertain ? "unknown" : "accepted-upload-pending"));
    }

    /// <summary>Reply UUID files use original authority without the free-send allow-list and singular reply remains unchanged.</summary>
    /// <returns>The asynchronous boundary check.</returns>
    [Test]
    public async Task ReplyFileKeepsOriginalAuthority() {
        using TeamsRoutingDatabase db = await TeamsRoutingDatabase.CreateAsync(false); using TeamsRoutingFixture fixture = new(db);
        long message = await Seed(fixture); Guid id = Guid.NewGuid(); await Ok(await Stage(fixture, id, message));
        MessageReplyRequest request = new() { ReplyId = id.ToString("D"), Format = "file", File = Descriptor(), Body = "report" };
        using HttpResponseMessage response = await fixture.Host.Send(HttpMethod.Post, Rest.Path("api/messages", message, "replies"), fixture.UserToken(db.RecipientId), new StringContent(Json.WriteString(request),Encoding.UTF8,"application/json"));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
        await Service(fixture).ProcessFileTransferAsync(default);
        Assert.That(((TeamsFileReceipt)(await fixture.Host.Services.GetRequiredService<ITeamsReplyService>().GetReplyAsync(db.RecipientId,message,id)).File).Stage, Is.EqualTo("awaiting-consent"));
        using HttpResponseMessage singular = await fixture.Host.Send(HttpMethod.Post, Rest.Path("api/messages", message, "reply"), fixture.UserToken(db.RecipientId), new StringContent(Json.WriteString(request),Encoding.UTF8,"application/json"));
        Assert.That(singular.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        using HttpResponseMessage other = await Stage(fixture, Guid.NewGuid(), message, caller: db.OtherId); Assert.That(other.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }

    /// <summary>A committed file reply answers its receipt although due retention cleanup would get no write slot.</summary>
    /// <returns>The asynchronous boundary check.</returns>
    [Test]
    [Parallelizable]
    [Description("A file reply which is committed answers its receipt, not database_busy, when no write slot is free afterwards")]
    public async Task ReplyFileAsync_NoSlotAfterCommit_AnswersReceipt() {
        using TeamsRoutingDatabase db = await TeamsRoutingDatabase.CreateAsync(false);
        IDBClient detaching = DetachingClient.Wrap(db.Entities.DBClient, out DetachingClient client);
        IEntityManager entities = TeamsClaimRevocation.Wrap(new EntityManager(detaching), out TeamsClaimRevocation claim);
        using TeamsRoutingFixture fixture = new(db, configureServices: services => {
            services.RemoveAll<IEntityManager>();
            services.AddSingleton(entities);
        });
        long message = await Seed(fixture); Guid id = Guid.NewGuid(); await Ok(await Stage(fixture, id, message));
        UnitOfWorkRunner runner = fixture.Host.Services.GetRequiredService<UnitOfWorkRunner>();
        HeldUnits? held = null;
        claim.OnNextTransaction(transaction => {
            held = HeldUnits.Take(runner, client);
            db.Entities.Insert<TeamsActivityObservation>()
                .Columns(x => x.MessageId, x => x.Key, x => x.RecipientId, x => x.ObservedAt, x => x.Replyable, x => x.ProtocolStatus, x => x.ExpiresAt)
                .Values(message + 1, "due", db.RecipientId, 1L, false, 200, 1L).ExecuteAsync(transaction).GetAwaiter().GetResult();
        });
        MessageReplyRequest request = new() { ReplyId = id.ToString("D"), Format = "file", File = Descriptor(), Body = "report" };

        using HttpResponseMessage response = await fixture.Host.Send(HttpMethod.Post, Rest.Path("api/messages", message, "replies"), fixture.UserToken(db.RecipientId),
            new StringContent(Json.WriteString(request), Encoding.UTF8, "application/json"));
        string answer = await response.Content.ReadAsStringAsync();
        Task<bool> next = runner.RunAsync(_ => Task.FromResult(true));
        bool slotFree = next.IsCompleted;
        long due = await db.Entities.Load<TeamsActivityObservation>(DB.Count()).Where(x => x.ExpiresAt == 1L).ExecuteScalarAsync<long>();
        await held!.ReleaseAsync();
        await next;

        Assert.That(slotFree, Is.False, "every write slot has to be taken after the commit");
        Assert.That(due, Is.EqualTo(1), "retention cleanup has to be due after the commit");
        Assert.That((await db.Entities.Load<TeamsFileTransfer>().ExecuteEntityAsync()).Stage, Is.EqualTo("consent-pending"));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), answer);
        MessageReplyDetails receipt = Json.Read<MessageReplyDetails>(answer);
        Assert.That(receipt.ReplyId, Is.EqualTo(id));
        Assert.That(receipt.State, Is.EqualTo("pending"));
        Assert.That(answer, Does.Contain("consent-pending"));
    }

    /// <summary>A file reply without description is stored with the digest of its payload without null entries.</summary>
    /// <returns>The asynchronous boundary check.</returns>
    [Test]
    [Parallelizable]
    public async Task ReplyAsync_FileWithoutDescription_StoresDigestWithoutNullEntries() {
        using TeamsRoutingDatabase db = await TeamsRoutingDatabase.CreateAsync(false); using TeamsRoutingFixture fixture = new(db);
        long message = await Seed(fixture); Guid id = Guid.Parse("7c1a9e02-3b4d-4f6a-8e21-5d90ab4c7e13"); await Ok(await Stage(fixture, id, message));
        MessageReplyRequest request = new() { ReplyId = id.ToString("D"), Format = "file", File = Descriptor() };

        using HttpResponseMessage response = await fixture.Host.Send(HttpMethod.Post, Rest.Path("api/messages", message, "replies"), fixture.UserToken(db.RecipientId),
            new StringContent(Json.WriteString(request), Encoding.UTF8, "application/json"));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
        Assert.That((await db.Entities.Load<TeamsFileTransfer>().ExecuteEntityAsync()).BodyHash, Is.EqualTo("07AF00841C9DB5A054FB989D456700A7375BDDE035C0FE65968F35C424CDACD2"));
    }

    /// <summary>The stage answer is accepted unchanged as the reply file, a misspelled descriptor field is not.</summary>
    /// <returns>The asynchronous boundary check.</returns>
    [Test]
    [Parallelizable]
    public async Task ReadRequestBodyAsync_StageAnswerAsReplyFile_IsAcceptedAndMisspelledFieldRefused() {
        using TeamsRoutingDatabase db = await TeamsRoutingDatabase.CreateAsync(false); using TeamsRoutingFixture fixture = new(db);
        long message = await Seed(fixture); Guid id = Guid.NewGuid();
        using HttpResponseMessage staged = await Stage(fixture, id, message);
        string answer = await staged.Content.ReadAsStringAsync();
        Assert.That(answer, Does.Contain("\"stage\"").And.Contain("\"expiresAt\"").And.Contain("\"uploadConfirmed\""));
        Task<HttpResponseMessage> Reply(string file) => fixture.Host.Send(HttpMethod.Post, Rest.Path("api/messages", message, "replies"), fixture.UserToken(db.RecipientId),
            new StringContent("{\"replyId\":\"" + id.ToString("D") + "\",\"format\":\"file\",\"body\":\"report\",\"file\":" + file + "}", Encoding.UTF8, "application/json"));

        using HttpResponseMessage misspelled = await Reply(answer.Replace("\"sha256\"", "\"sha265\""));
        string refusal = await misspelled.Content.ReadAsStringAsync();
        using HttpResponseMessage accepted = await Reply(answer);

        Assert.That(misspelled.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), refusal);
        Assert.That(refusal, Does.Contain("Unknown fields in the request body: file.sha265."));
        Assert.That(accepted.StatusCode, Is.EqualTo(HttpStatusCode.OK), await accepted.Content.ReadAsStringAsync());
    }

    /// <summary>A background file reply uses the native SDK app credential handler and serialized consent without an inbound HTTP context.</summary>
    /// <returns>The asynchronous boundary check.</returns>
    [Test]
    public async Task BackgroundFileReplyUsesNativeAppAuthentication() {
        using TeamsRoutingDatabase db = await TeamsRoutingDatabase.CreateAsync(false);
        Mock<IAuthorizationHeaderProvider> provider = new(MockBehavior.Strict);
        provider.Setup(auth => auth.CreateAuthorizationHeaderForAppAsync("https://api.botframework.com/.default",
                It.Is<AuthorizationHeaderProviderOptions>(value => value.AcquireTokenOptions.AuthenticationOptionsName == "AzureAd"),
                It.IsAny<CancellationToken>())).ReturnsAsync("Bearer synthetic-file-sdk-credential");
        using TeamsRoutingFixture fixture = new(db, configureServices: services => {
            services.RemoveAll<IAuthorizationHeaderProvider>();
            services.AddSingleton(provider.Object);
        }, preserveOutboundAuthentication: true);
        long message = await Seed(fixture);
        Guid id = Guid.NewGuid();
        await Ok(await Stage(fixture, id, message));
        MessageReplyRequest request = new() { ReplyId = id.ToString("D"), Format = "file", File = Descriptor(), Body = "Bericht ß für Toni 📄" };
        await Ok(await fixture.Host.Send(HttpMethod.Post, Rest.Path("api/messages", message, "replies"), fixture.UserToken(db.RecipientId),
            new StringContent(Json.WriteString(request), Encoding.UTF8, "application/json")));
        Assert.That(fixture.Host.Connector.Bodies, Is.Empty);
        Assert.That(fixture.Host.Services.GetRequiredService<Microsoft.AspNetCore.Http.IHttpContextAccessor>().HttpContext, Is.Null);
        await Service(fixture).ProcessFileTransferAsync(default);
        Assert.That(fixture.Host.Connector.HasBearerAuthorization, Is.True);
        Assert.That(fixture.Host.Connector.Bodies, Has.Count.EqualTo(1));
        Assert.That(((TeamsFileReceipt)(await fixture.Host.Services.GetRequiredService<ITeamsReplyService>().GetReplyAsync(db.RecipientId, message, id)).File).Stage, Is.EqualTo("awaiting-consent"));
        provider.VerifyAll();
    }

    /// <summary>Claimed writes become Unknown after restart, while unclaimed uploaded work resumes once.</summary>
    /// <param name="stage">The synthetic case variant.</param>
    /// <returns>The asynchronous boundary check.</returns>
    [TestCase("consent-sending"), TestCase("upload-sending"), TestCase("final-sending")]
    public async Task RestartNeverReclaimsNativeWrite(string stage) {
        using TeamsRoutingDatabase db = await TeamsRoutingDatabase.CreateAsync(false); using TeamsRoutingFixture fixture = await Fixture(db);
        Guid id = Guid.NewGuid(); await Start(fixture,id);
        await db.Entities.Update<TeamsFileTransfer>().Set(x => x.Stage == stage, x => x.LeaseUntil == 1).ExecuteAsync();
        using IServiceScope restart = fixture.Host.Services.CreateScope();
        await restart.ServiceProvider.GetRequiredService<ITeamsFileTransferService>().ProcessFileTransferAsync(default);
        Assert.That((await Receipt(fixture,id)).State, Is.EqualTo("unknown"));
        Assert.That(fixture.Host.Connector.Bodies, Is.Empty);
        Assert.That(await Service(fixture).ProcessFileTransferAsync(default), Is.False);
    }

    /// <summary>Local expiry removes bytes and capabilities without resurrecting the UUID or extending inbound retention.</summary>
    /// <returns>The asynchronous boundary check.</returns>
    [Test]
    public async Task ExpiryPurgesBytesAndKeepsSafeReceipt() {
        using TeamsRoutingDatabase db = await TeamsRoutingDatabase.CreateAsync(false); using TeamsRoutingFixture fixture = await Fixture(db);
        Guid id = Guid.NewGuid(); await Start(fixture,id); await Service(fixture).ProcessFileTransferAsync(default);
        string context = Context(fixture);
        await db.Entities.Update<TeamsFileTransfer>().Set(x => x.ExpiresAt == 1).ExecuteAsync();
        await Service(fixture).ProcessFileTransferAsync(default);
        TeamsSendReceipt expired = await Receipt(fixture,id);
        Assert.That(expired.File.Stage, Is.EqualTo("expired")); Assert.That(expired.State, Is.EqualTo("failed"));
        Assert.That(await db.Entities.Load<TeamsFileChunk>(DB.Count()).ExecuteScalarAsync<long>(), Is.Zero);
        TeamsFileTransfer row = await db.Entities.Load<TeamsFileTransfer>().ExecuteEntityAsync();
        Assert.That(row.ContextHash, Is.Null); Assert.That(row.Data, Does.Not.Contain(context).And.Not.Contain("tempauth"));
        using HttpResponseMessage late = await Callback(fixture, Consent(context)); Assert.That(late.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        await Ok(await Send(fixture,Request(id)));
        Assert.That(fixture.Host.Connector.Bodies, Has.Count.EqualTo(1));
    }

    /// <summary>Caller removal or target uninstall after consent prevents upload and final native effects.</summary>
    /// <param name="uninstall">The synthetic case variant.</param>
    /// <returns>The asynchronous boundary check.</returns>
    [TestCase(false), TestCase(true)]
    public async Task CurrentAuthorityIsRecheckedBeforeUpload(bool uninstall) {
        using TeamsRoutingDatabase db = await TeamsRoutingDatabase.CreateAsync(false); using TeamsAttachmentSourceHandler provider = new(); using TeamsRoutingFixture fixture = await Fixture(db,provider);
        Guid id = Guid.NewGuid(); await Start(fixture,id); await Service(fixture).ProcessFileTransferAsync(default);
        await Ok(await Callback(fixture,Consent(Context(fixture))));
        if (uninstall) await db.Entities.Update<TeamsTarget>().Set(x => x.Installed == false).ExecuteAsync();
        else await db.Entities.Update<Backend.Models.Users.User>().Set(x => x.Enabled == false).Where(x => x.Id == db.RecipientId).ExecuteAsync();
        await Service(fixture).ProcessFileTransferAsync(default);
        Assert.That((await db.Entities.Load<TeamsSend>().ExecuteEntityAsync()).State, Is.EqualTo(DeliveryState.Failed));
        Assert.That(provider.Requests, Is.Empty); Assert.That(fixture.Host.Connector.Bodies, Has.Count.EqualTo(1));
    }

    /// <summary>Unqualified upload destinations cannot authorize network IO; raw observations disclose omissions.</summary>
    /// <param name="url">The synthetic case variant.</param>
    /// <returns>The asynchronous boundary check.</returns>
    [TestCase("https://evil.invalid/x?tempauth=private"), TestCase("https://tenant.sharepoint.com/x"), TestCase("http://tenant.sharepoint.com/x?tempauth=private")]
    public async Task CallbackUploadQualificationAndOmissions(string url) {
        using TeamsRoutingDatabase db = await TeamsRoutingDatabase.CreateAsync(false); using TeamsRoutingFixture fixture = await Fixture(db);
        Guid id = Guid.NewGuid(); await Start(fixture,id); await Service(fixture).ProcessFileTransferAsync(default); string context = Context(fixture);
        Dictionary<string,object?> wire = Consent(context); ((Dictionary<string,object>)((Dictionary<string,object>)wire["value"]!)["uploadInfo"])["uploadUrl"] = url;
        using HttpResponseMessage reject = await Callback(fixture,wire); Assert.That(reject.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        List<TeamsActivityObservation> observations = new();
        await foreach (TeamsActivityObservation item in db.Entities.Load<TeamsActivityObservation>().ExecuteEntitiesAsync()) observations.Add(item);
        TeamsActivityObservation callback = observations.Single(x => Encoding.UTF8.GetString(x.RawActivity).Contains("fileConsent/invoke"));
        TeamsActivityDetails safe = await fixture.Host.Services.GetRequiredService<ITeamsActivityService>().GetActivityAsync(db.RecipientId,callback.MessageId);
        string view = Json.WriteString(safe);
        Assert.That(view, Does.Not.Contain(context).And.Not.Contain("tempauth=private"));
        Assert.That(safe.Protocol.Outcome, Is.EqualTo("file-consent-rejected"));
        Assert.That(safe.Omissions.Any(x => x.Path == "/value/context"), Is.True);
    }

    /// <summary>The actual local ceiling is accepted and interrupted chunks never publish.</summary>
    /// <param name="interrupted">The synthetic case variant.</param>
    /// <returns>The asynchronous boundary check.</returns>
    [TestCase(false), TestCase(true)]
    public async Task BoundedChunkWriterMeasuresRealCeilingAndInterruption(bool interrupted) {
        using TeamsRoutingDatabase db = await TeamsRoutingDatabase.CreateAsync(false); using TeamsRoutingFixture fixture = await Fixture(db);
        long size = interrupted ? 2_500_000 : TeamsFileTransferService.MaxFileSendBytes;
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] piece = Enumerable.Repeat((byte)0x5a,65536).ToArray();
        for (long remaining = size; remaining > 0; remaining -= Math.Min(remaining,piece.Length)) hash.AppendData(piece,0,(int)Math.Min(remaining,piece.Length));
        MessageFileDescriptor descriptor = new() { Name = "report.md", ContentType = "text/markdown", Size = size, Sha256 = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant() };
        using TeamsGeneratedStream source = new(size, interrupted ? 1_500_000 : long.MaxValue);
        if (interrupted) {
            Assert.ThrowsAsync<Backend.Errors.Exceptions.MessageReplyException>(async () => await Service(fixture).StageFileAsync(db.RecipientId,0,Guid.NewGuid(),descriptor,source,default));
            Assert.That(await db.Entities.Load<TeamsFileChunk>(DB.Count()).ExecuteScalarAsync<long>(), Is.Zero);
        } else {
            TeamsFileReceipt staged = await Service(fixture).StageFileAsync(db.RecipientId,0,Guid.NewGuid(),descriptor,source,default);
            Assert.That(staged.Stage, Is.EqualTo("ready")); Assert.That(staged.Size, Is.EqualTo(62_586_880));
            Assert.That(await db.Entities.Load<TeamsFileChunk>(DB.Count()).ExecuteScalarAsync<long>(), Is.EqualTo(60));
        }
        Assert.That(fixture.Host.Connector.Bodies, Is.Empty);
    }

    /// <summary>Two workers cannot claim a second consent send while the first response is pending.</summary>
    /// <returns>The asynchronous boundary check.</returns>
    [Test]
    public async Task ConcurrentWorkersClaimOneConsentWrite() {
        using TeamsRoutingDatabase db = await TeamsRoutingDatabase.CreateAsync(false); using TeamsRoutingFixture fixture = await Fixture(db);
        Guid id = Guid.NewGuid(); await Start(fixture,id);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Host.Connector.ResponseBarrier = release.Task;
        Task<bool> first = Service(fixture).ProcessFileTransferAsync(default);
        await fixture.Host.Connector.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        using IServiceScope second = fixture.Host.Services.CreateScope();
        Assert.That(await second.ServiceProvider.GetRequiredService<ITeamsFileTransferService>().ProcessFileTransferAsync(default), Is.False);
        release.SetResult(); await first;
        Assert.That(fixture.Host.Connector.Bodies, Has.Count.EqualTo(1));
        Assert.That((await Receipt(fixture,id)).File.Stage, Is.EqualTo("awaiting-consent"));
    }

    /// <summary>The registered bounded capture loop also runs staged outbound consent work.</summary>
    /// <returns>The asynchronous boundary check.</returns>
    [Test]
    public async Task HostedWorkerDrainsCommittedFileRequest() {
        using TeamsRoutingDatabase db = await TeamsRoutingDatabase.CreateAsync(false);
        await db.SetSendersAsync(db.RecipientId);
        using TeamsRoutingFixture fixture = new(db, configureServices: services => services.AddHostedService<TeamsAttachmentCaptureWorker>());
        Guid id = Guid.NewGuid(); await Start(fixture,id);
        using CancellationTokenSource budget = new(TimeSpan.FromSeconds(10));
        while ((await Receipt(fixture,id)).File.Stage != "awaiting-consent") await Task.Delay(25,budget.Token);
        Assert.That(fixture.Host.Connector.Bodies, Has.Count.EqualTo(1));
    }

    /// <summary>Unclaimed uploaded final work resumes in a fresh service, but a missing final confirmation never replays.</summary>
    /// <param name="uncertain">Whether final Connector confirmation is absent.</param>
    /// <returns>The asynchronous boundary check.</returns>
    [TestCase(false), TestCase(true)]
    public async Task FinalStageResumeAndUnknownAreDistinct(bool uncertain) {
        using TeamsRoutingDatabase db = await TeamsRoutingDatabase.CreateAsync(false); using TeamsRoutingFixture fixture = await Fixture(db);
        Guid id = Guid.NewGuid(); await Start(fixture,id); await Service(fixture).ProcessFileTransferAsync(default);
        await Ok(await Callback(fixture,Consent(Context(fixture)))); await Service(fixture).ProcessFileTransferAsync(default);
        fixture.Host.Connector.ResponseBody = uncertain ? "{}" : "{\"id\":\"final-card\"}";
        using IServiceScope restart = fixture.Host.Services.CreateScope();
        await restart.ServiceProvider.GetRequiredService<ITeamsFileTransferService>().ProcessFileTransferAsync(default);
        TeamsSendReceipt receipt = await Receipt(fixture,id);
        Assert.That(receipt.State, Is.EqualTo(uncertain ? "unknown" : "sent"));
        Assert.That(receipt.File.FinalActivityId, Is.EqualTo(uncertain ? null : "final-card"));
        await Ok(await Send(fixture,Request(id)));
        Assert.That(await Service(fixture).ProcessFileTransferAsync(default), Is.False);
        Assert.That(fixture.Host.Connector.Bodies, Has.Count.EqualTo(2));
    }

    /// <summary>A personal conversation preparation is claimed separately and confirmed before consent.</summary>
    /// <param name="uncertain">Whether native creation confirmation is missing.</param>
    /// <returns>The asynchronous boundary check.</returns>
    [TestCase(false), TestCase(true)]
    public async Task PersonalCreationIsASeparateClaimedStage(bool uncertain) {
        using TeamsRoutingDatabase db = await TeamsRoutingDatabase.CreateAsync(false); using TeamsRoutingFixture fixture = await Fixture(db);
        await Seed(fixture,"channel"); Guid id = Guid.NewGuid(); await Ok(await Stage(fixture,id));
        TeamsPerson person = await db.Entities.Load<TeamsPerson>().ExecuteEntityAsync();
        TeamsSendRequest request = Request(id); request.Target = new() { UserId = person.UserId };
        await Ok(await Send(fixture,request));
        Assert.That((await Receipt(fixture,id)).File.Stage, Is.EqualTo("personal-pending"));
        fixture.Host.Connector.ResponseBody = uncertain ? "{}" : "{\"id\":\"created-personal\"}";
        await Service(fixture).ProcessFileTransferAsync(default);
        Assert.That((await Receipt(fixture,id)).File.Stage, Is.EqualTo(uncertain ? "unknown" : "consent-pending"));
        Assert.That(fixture.Host.Connector.Bodies, Has.Count.EqualTo(1));
        if (!uncertain) {
            Assert.That((await Receipt(fixture,id)).ResolvedConversationId, Is.EqualTo("created-personal"));
            fixture.Host.Connector.ResponseBody = "{\"id\":\"consent-card\"}";
            await Service(fixture).ProcessFileTransferAsync(default);
            Assert.That((await Receipt(fixture,id)).File.Stage, Is.EqualTo("awaiting-consent"));
            Assert.That(fixture.Host.Connector.Bodies, Has.Count.EqualTo(2));
        } else Assert.That(await Service(fixture).ProcessFileTransferAsync(default), Is.False);
    }

    /// <summary>Markdown bytes and MIME are transported without parsing or conversion through native consent.</summary>
    /// <returns>The asynchronous boundary check.</returns>
    [Test]
    public async Task MarkdownBytesRemainExactThroughFinalInfo() {
        using TeamsRoutingDatabase db = await TeamsRoutingDatabase.CreateAsync(false);
        byte[] markdown = Encoding.UTF8.GetBytes("# supplied Markdown\nü\0 literal bytes"); byte[]? uploaded = null;
        using TeamsAttachmentSourceHandler provider = new() { Respond = async (request, ct) => { uploaded = await request.Content!.ReadAsByteArrayAsync(ct); return new(HttpStatusCode.OK); } };
        using TeamsRoutingFixture fixture = await Fixture(db,provider); await Seed(fixture); Guid id = Guid.NewGuid();
        MessageFileDescriptor descriptor = Descriptor(markdown); descriptor.Name = "report.md"; descriptor.ContentType = "text/markdown";
        await Ok(await Stage(fixture,id,bytes:markdown,descriptor:descriptor));
        TeamsSendRequest request = Request(id); request.File = descriptor; await Ok(await Send(fixture,request));
        await Service(fixture).ProcessFileTransferAsync(default);
        Dictionary<string,object?> callback = Consent(Context(fixture));
        Dictionary<string,object> upload = (Dictionary<string,object>)((Dictionary<string,object>)callback["value"]!)["uploadInfo"];
        upload["name"] = "report.md"; upload["fileType"] = "md";
        await Ok(await Callback(fixture,callback)); await Service(fixture).ProcessFileTransferAsync(default); await Service(fixture).ProcessFileTransferAsync(default);
        Assert.That(uploaded, Is.EqualTo(markdown)); Assert.That((await Receipt(fixture,id)).State, Is.EqualTo("sent"));
        Assert.That(fixture.Host.Connector.Bodies.Last(), Does.Contain("report.md").And.Contain("fileType"));
    }

    /// <summary>Callback bot, tenant, personal conversation and supplementary AAD values remain bound to the saved request.</summary>
    /// <param name="dimension">The independently corrupted callback identity component.</param>
    /// <returns>The asynchronous boundary check.</returns>
    [TestCase("bot"), TestCase("tenant"), TestCase("conversation"), TestCase("personal"), TestCase("aad")]
    public async Task CallbackTupleCannotBeRebound(string dimension) {
        using TeamsRoutingDatabase db = await TeamsRoutingDatabase.CreateAsync(false); using TeamsRoutingFixture fixture = await Fixture(db);
        Guid id = Guid.NewGuid(); await Seed(fixture);
        await db.Entities.Update<TeamsPerson>().Set(x => x.AadObjectId == "known-aad").ExecuteAsync();
        await Ok(await Stage(fixture,id)); await Ok(await Send(fixture,Request(id))); await Service(fixture).ProcessFileTransferAsync(default);
        Dictionary<string,object?> callback = Consent(Context(fixture));
        if (dimension == "bot") ((Dictionary<string,object>)callback["recipient"]!)["id"] = "other-bot";
        if (dimension == "tenant") ((Dictionary<string,object>)((Dictionary<string,object>)callback["channelData"]!)["tenant"])["id"] = Guid.NewGuid().ToString("D");
        if (dimension == "conversation") ((Dictionary<string,object>)callback["conversation"]!)["id"] = "other-conversation";
        if (dimension == "personal") ((Dictionary<string,object>)callback["conversation"]!)["conversationType"] = "groupChat";
        if (dimension == "aad") ((Dictionary<string,object>)callback["from"]!)["aadObjectId"] = "other-aad";
        using HttpResponseMessage response = await Callback(fixture,callback);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That((await Receipt(fixture,id)).File.Stage, Is.EqualTo("awaiting-consent"));
        Assert.That(fixture.Host.Connector.Bodies, Has.Count.EqualTo(1));
    }

    /// <summary>Ordinary native HTTP failures retain their original exception object and safe message.</summary>
    /// <returns>The asynchronous boundary check.</returns>
    [Test]
    public async Task OrdinaryFileHttpFailurePreservesExceptionAndMessage() {
        using TeamsRoutingDatabase db = await TeamsRoutingDatabase.CreateAsync(false);
        using LogCapture capture = new();
        await db.SetSendersAsync(db.RecipientId);
        using TeamsRoutingFixture fixture = new(db,
            configureServices: services => services.AddLogging(builder => builder.AddProvider(capture)));
        Guid id = Guid.NewGuid(); await Start(fixture, id);
        HttpRequestException expected = new("synthetic safe file-stage cause", null, HttpStatusCode.BadGateway);
        fixture.Host.Connector.Failure = expected;
        await Service(fixture).ProcessFileTransferAsync(default);
        Assert.That((await Receipt(fixture, id)).State, Is.EqualTo("unknown"));
        Assert.That(fixture.Host.Connector.Bodies, Has.Count.EqualTo(1));
        Assert.That(capture.Entries.Any(entry => ReferenceEquals(entry.Exception, expected)), Is.True);
        Assert.That(string.Join("\n", capture.Messages), Does.Contain(expected.Message));
    }

    /// <summary>Native Connector stage rejections retain safe status and code without logging capability-bearing input.</summary>
    /// <param name="stage">The claimed native Connector stage.</param>
    /// <returns>The asynchronous boundary check.</returns>
    [TestCase("consent-sending"), TestCase("personal-sending"), TestCase("final-sending")]
    public async Task KnownQuotingFileSdkFailureRetainsSafeFramesWithoutCapability(string stage) {
        using TeamsRoutingDatabase db = await TeamsRoutingDatabase.CreateAsync(false);
        using LogCapture capture = new();
        await db.SetSendersAsync(db.RecipientId);
        using TeamsRoutingFixture fixture = new(db,
            configureServices: services => services.AddLogging(builder => builder.AddProvider(capture)));
        Guid id = Guid.NewGuid();
        if (stage == "personal-sending") {
            await Seed(fixture, "channel");
            await Ok(await Stage(fixture, id));
            TeamsPerson person = await db.Entities.Load<TeamsPerson>().ExecuteEntityAsync();
            TeamsSendRequest request = Request(id);
            request.Target = new() { UserId = person.UserId };
            await Ok(await Send(fixture, request));
        } else {
            await Start(fixture, id);
            if (stage == "final-sending") {
                await Service(fixture).ProcessFileTransferAsync(default);
                await Ok(await Callback(fixture, Consent(Context(fixture))));
                await Service(fixture).ProcessFileTransferAsync(default);
            }
        }
        int priorRequests = fixture.Host.Connector.Bodies.Count;
        const string PrivateInput = "https://tenant.sharepoint.com/file?tempauth=synthetic-file-log-private";
        fixture.Host.Connector.Status = HttpStatusCode.Forbidden;
        fixture.Host.Connector.ResponseBody = "{\"error\":{\"code\":\"ForbiddenFileConsent\",\"message\":\"" + PrivateInput + "\"}}";
        await Service(fixture).ProcessFileTransferAsync(default);
        Assert.That((await Receipt(fixture, id)).State, Is.EqualTo("unknown"));
        Assert.That(fixture.Host.Connector.Bodies, Has.Count.EqualTo(priorRequests + 1));
        Assert.That(capture.Entries.Any(entry => entry.Level == LogLevel.Warning && entry.Exception == null &&
            entry.Fields.GetValueOrDefault("Stage") as string == stage), Is.True);
        string logged = string.Join("\n", capture.Messages);
        Assert.That(capture.Entries.Any(entry => entry.Level == LogLevel.Warning && entry.Exception == null &&
            entry.Fields.GetValueOrDefault("HttpStatus") is 403 && entry.Fields.GetValueOrDefault("TeamsStatus") is 403 &&
            entry.Fields.GetValueOrDefault("TeamsCode") as string == "ForbiddenFileConsent"), Is.True);
        Assert.That(logged, Does.Contain("BotHttpClient").And.Contain("HandleResponseAsync"));
        Assert.That(logged, Does.Not.Contain(PrivateInput).And.Not.Contain("synthetic-file-log-private"));
    }

    /// <summary>A native credential failure records its HTTP cause without claiming a received Connector rejection.</summary>
    /// <returns>The asynchronous boundary check.</returns>
    [Test]
    public async Task FileCredentialFailureDoesNotClaimConnectorResponse() {
        using TeamsRoutingDatabase db = await TeamsRoutingDatabase.CreateAsync(false);
        using LogCapture capture = new();
        HttpRequestException expected = new("synthetic safe credential failure", null, HttpStatusCode.Unauthorized);
        Mock<IAuthorizationHeaderProvider> provider = new(MockBehavior.Strict);
        provider.Setup(auth => auth.CreateAuthorizationHeaderForAppAsync(It.IsAny<string>(),
            It.IsAny<AuthorizationHeaderProviderOptions>(), It.IsAny<CancellationToken>())).ThrowsAsync(expected);
        await db.SetSendersAsync(db.RecipientId);
        using TeamsRoutingFixture fixture = new(db, configureServices: services => {
            services.RemoveAll<IAuthorizationHeaderProvider>();
            services.AddSingleton(provider.Object);
            services.AddLogging(builder => builder.AddProvider(capture));
        }, preserveOutboundAuthentication: true);
        Guid id = Guid.NewGuid();
        await Start(fixture, id);
        await Service(fixture).ProcessFileTransferAsync(default);
        provider.VerifyAll();
        Assert.That(fixture.Host.Connector.Bodies, Is.Empty);
        Assert.That(capture.Entries.Any(entry => ReferenceEquals(entry.Exception, expected) &&
            entry.Fields.GetValueOrDefault("HttpStatus") is 401 && entry.Fields.GetValueOrDefault("TeamsStatus") == null &&
            entry.Fields.GetValueOrDefault("TeamsCode") == null), Is.True);
        Assert.That((await Receipt(fixture, id)).State, Is.EqualTo("unknown"));
        Assert.That(await Service(fixture).ProcessFileTransferAsync(default), Is.False);
    }

    /// <summary>Concurrent native file stages retain only their own bounded Connector response metadata.</summary>
    /// <returns>The asynchronous boundary check.</returns>
    [Test]
    public async Task ConcurrentFileStagesDoNotShareResponseObservation() {
        using TeamsRoutingDatabase firstDb = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingDatabase secondDb = await TeamsRoutingDatabase.CreateAsync(false);
        using LogCapture firstLog = new();
        using LogCapture secondLog = new();
        await firstDb.SetSendersAsync(firstDb.RecipientId);
        using TeamsRoutingFixture first = new(firstDb,
            configureServices: services => services.AddLogging(builder => builder.AddProvider(firstLog)));
        await secondDb.SetSendersAsync(secondDb.RecipientId);
        using TeamsRoutingFixture second = new(secondDb,
            configureServices: services => services.AddLogging(builder => builder.AddProvider(secondLog)));
        Guid firstId = Guid.NewGuid();
        Guid secondId = Guid.NewGuid();
        await Start(first, firstId);
        await Start(second, secondId);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        first.Host.Connector.ResponseBarrier = release.Task;
        second.Host.Connector.ResponseBarrier = release.Task;
        first.Host.Connector.Status = HttpStatusCode.Forbidden;
        second.Host.Connector.Status = HttpStatusCode.TooManyRequests;
        first.Host.Connector.ResponseBody = "{\"error\":{\"code\":\"FirstFileRejected\"}}";
        second.Host.Connector.ResponseBody = "{\"error\":{\"code\":\"SecondFileThrottled\"}}";
        Task firstAttempt = Service(first).ProcessFileTransferAsync(default);
        Task secondAttempt = Service(second).ProcessFileTransferAsync(default);
        await Task.WhenAll(first.Host.Connector.Started.Task, second.Host.Connector.Started.Task).WaitAsync(TimeSpan.FromSeconds(10));
        release.SetResult();
        await Task.WhenAll(firstAttempt, secondAttempt);
        Assert.That(first.Host.Connector.Bodies, Has.Count.EqualTo(1));
        Assert.That(second.Host.Connector.Bodies, Has.Count.EqualTo(1));
        Assert.That(firstLog.Entries.Any(entry => entry.Fields.GetValueOrDefault("TeamsStatus") is 403 &&
            entry.Fields.GetValueOrDefault("TeamsCode") as string == "FirstFileRejected"), Is.True);
        Assert.That(secondLog.Entries.Any(entry => entry.Fields.GetValueOrDefault("TeamsStatus") is 429 &&
            entry.Fields.GetValueOrDefault("TeamsCode") as string == "SecondFileThrottled"), Is.True);
        Assert.That(string.Join("\n", firstLog.Messages), Does.Not.Contain("SecondFileThrottled"));
        Assert.That(string.Join("\n", secondLog.Messages), Does.Not.Contain("FirstFileRejected"));
        Assert.That((await Receipt(first, firstId)).State, Is.EqualTo("unknown"));
        Assert.That((await Receipt(second, secondId)).State, Is.EqualTo("unknown"));
    }

    /// <summary>A known input-quoting inner cause suppresses the complete unsafe exception chain only.</summary>
    /// <returns>The asynchronous boundary check.</returns>
    [Test]
    public async Task KnownQuotingFileInnerCauseDoesNotLeakThroughOuterException() {
        using TeamsRoutingDatabase db = await TeamsRoutingDatabase.CreateAsync(false);
        using LogCapture capture = new();
        await db.SetSendersAsync(db.RecipientId);
        using TeamsRoutingFixture fixture = new(db,
            configureServices: services => services.AddLogging(builder => builder.AddProvider(capture)));
        Guid id = Guid.NewGuid(); await Start(fixture, id);
        const string PrivateInput = "https://tenant.sharepoint.com/file?tempauth=synthetic-inner-file-private";
        fixture.Host.Connector.Failure = new InvalidOperationException("ordinary wrapper", new FormatException(PrivateInput));
        await Service(fixture).ProcessFileTransferAsync(default);
        Assert.That((await Receipt(fixture, id)).State, Is.EqualTo("unknown"));
        Assert.That(fixture.Host.Connector.Bodies, Has.Count.EqualTo(1));
        Assert.That(capture.Entries.Any(entry => entry.Level == LogLevel.Warning && entry.Exception == null &&
            entry.Fields.GetValueOrDefault("Stage") as string == "consent-sending"), Is.True);
        string logged = string.Join("\n", capture.Messages);
        Assert.That(logged, Does.Contain(typeof(FormatException).FullName));
        Assert.That(logged, Does.Not.Contain(PrivateInput).And.Not.Contain("synthetic-inner-file-private"));
    }

    /// <summary>The pinned IHttpService route forwards cancellation through the qualified upload handler without replay.</summary>
    /// <returns>The asynchronous boundary check.</returns>
    [Test]
    public async Task FileUploadBudgetCancelsQualifiedHttpServiceWrite() {
        using TeamsRoutingDatabase db = await TeamsRoutingDatabase.CreateAsync(false);
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using TeamsAttachmentSourceHandler provider = new() { Respond = async (request, ct) => {
            Assert.That(request.Headers.Authorization, Is.Null);
            Assert.That(ct.CanBeCanceled, Is.True);
            started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return new HttpResponseMessage(HttpStatusCode.Created);
        } };
        using TeamsRoutingFixture fixture = await Fixture(db, provider); Guid id = Guid.NewGuid(); await Start(fixture, id);
        await Service(fixture).ProcessFileTransferAsync(default);
        await Ok(await Callback(fixture, Consent(Context(fixture))));
        using CancellationTokenSource cancel = new();
        Task<bool> write = Service(fixture).ProcessFileTransferAsync(cancel.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10)); cancel.Cancel();
        Assert.That(await write.WaitAsync(TimeSpan.FromSeconds(5)), Is.True);
        Assert.That((await Receipt(fixture, id)).State, Is.EqualTo("unknown"));
        Assert.That(await Service(fixture).ProcessFileTransferAsync(default), Is.False);
        Assert.That(provider.Requests, Has.Count.EqualTo(1));
        Assert.That(fixture.Host.Connector.Bodies, Has.Count.EqualTo(1));
    }

}
