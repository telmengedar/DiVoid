using Microsoft.Extensions.Configuration;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Backend.Models.Messages;
using Backend.Services.Messages;
using Backend.Services.Teams;
using Backend.tests.Fixtures;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Http;
using Microsoft.Identity.Abstractions;
using Moq;
using Pooshit.Http;
using Pooshit.Json;
using Pooshit.Ocelot.Tokens;

namespace Backend.tests.Tests;

/// <summary>Private capture contracts exercised through native signed Startup and injected byte providers.</summary>
[TestFixture, Parallelizable]
public sealed class TeamsAttachmentCaptureTests {
    const string DocumentUrl = "https://tenant.sharepoint.com/path/a%2Fb?tempauth=keep%2B%2F%3D&x=%2520";
    static object Document(string url = DocumentUrl, string name = "sample.zip") => new Dictionary<string, object> {
        ["contentType"] = "application/vnd.microsoft.teams.file.download.info", ["name"] = name,
        ["content"] = new Dictionary<string, object> { ["downloadUrl"] = url, ["fileType"] = "zip" }
    };
    static object Embedded(byte[] bytes, string mime = "application/pdf", string name = "../sample.pdf") => new Dictionary<string, object> {
        ["contentType"] = mime, ["name"] = name, ["contentUrl"] = $"data:{mime};base64,{Convert.ToBase64String(bytes)}"
    };
    static TeamsRoutingFixture Fixture(TeamsRoutingDatabase database, TeamsAttachmentSourceHandler? source = null,
        bool worker = false, Mock<IAuthorizationHeaderProvider>? auth = null,
        Action<IServiceCollection>? configure = null) => new(database,
        configureServices: services => {
            foreach (string name in new[] { "TeamsAttachmentInline", "TeamsAttachmentFile" })
                services.Configure<HttpClientFactoryOptions>(name, options => options.HttpMessageHandlerBuilderActions.Add(builder => builder.PrimaryHandler = source ?? new TeamsAttachmentSourceHandler()));
            if (auth != null) { services.RemoveAll<IAuthorizationHeaderProvider>(); services.AddSingleton(auth.Object); }
            if (worker) services.AddHostedService<TeamsAttachmentCaptureWorker>();
            configure?.Invoke(services);
        }, preserveOutboundAuthentication: auth != null);

    static async Task<long> Post(TeamsRoutingFixture fixture, params object[] attachments) {
        Dictionary<string, object?> wire = TeamsWebhookFixture.Activity();
        wire["attachments"] = attachments;
        ((Dictionary<string, object?>)wire["conversation"]!)["conversationType"] = "personal";
        using HttpResponseMessage response = await fixture.Host.PostBody(fixture.Host.Token(), new StringContent(Json.WriteString(wire), Encoding.UTF8, "application/json"));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
        return (await fixture.Database.Entities.Load<TeamsActivityObservation>().ExecuteEntityAsync()).MessageId;
    }
    static TeamsAttachmentCaptureService Service(TeamsRoutingFixture fixture) => fixture.Host.Services.GetRequiredService<TeamsAttachmentCaptureService>();
    static Task<TeamsAttachmentCapture> Row(TeamsRoutingFixture fixture) => fixture.Database.Entities.Load<TeamsAttachmentCapture>().ExecuteEntityAsync();
    static Task<HttpResponseMessage> Content(TeamsRoutingFixture fixture, long id, long? caller = null, int index = 0) => fixture.Host.Send(HttpMethod.Get,
        $"api/messages/{id}/teams/attachments/{index}/content", fixture.UserToken(caller ?? fixture.Database.RecipientId));

    /// <summary>Disabled Teams leaves the ordinary native application host constructible without any Teams service.</summary>
    [Test, Parallelizable]
    public void Startup_TeamsDisabled_OrdinaryApplicationServicesResolve() {
        using TeamsWebhookFixture host = new(overrides: new Dictionary<string, string?> { ["Teams:Enabled"] = "false" });
        Assert.That(host.Services.GetRequiredService<IMessageService>(), Is.Not.Null);
        Assert.That(host.Services.GetService<ITeamsIngestService>(), Is.Null);
        Assert.That(host.Services.GetService<ITeamsActivityService>(), Is.Null);
        Assert.That(host.Services.GetService<ITeamsReplyService>(), Is.Null);
        Assert.That(host.Services.GetService<ITeamsSendService>(), Is.Null);
        Assert.That(host.Services.GetService<ITeamsFileTransferService>(), Is.Null);
        Assert.That(host.Services.GetService<ITeamsDirectoryService>(), Is.Null);
        Assert.That(host.Services.GetService<ITeamsApprovalService>(), Is.Null);
        Assert.That(host.Services.GetService<ITeamsRetentionService>(), Is.Null);
    }

    /// <summary>A file name shortened for storage keeps surrogate pairs whole.</summary>
    /// <param name="postgres">Whether PostgreSQL is selected.</param>
    /// <returns>The asynchronous qualification.</returns>
    [TestCase(false), TestCase(true)]
    [Parallelizable]
    [Description("DiVoid #46306: an attachment name cut inside a surrogate pair leaves the pair out and is stored.")]
    public async Task SafeName_NameCutInsideSurrogatePair_StoresWholeCharacters(bool postgres) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(postgres);
        using TeamsRoutingFixture fixture = Fixture(database);
        string kept = new('n', 199);

        await Post(fixture, Document(name: kept + "\U0001F600.zip"));

        Assert.That((await Row(fixture)).DownloadName, Is.EqualTo(kept));
    }

    /// <summary>A file name shortened for storage keeps a surrogate pair which ends at the limit.</summary>
    /// <returns>The asynchronous qualification.</returns>
    [Test, Parallelizable]
    [Description("DiVoid #46306: an attachment name keeps its first 200 UTF-16 code units, a pair ending there included.")]
    public async Task SafeName_NameOverLimit_StoresItUpToTheLimit() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = Fixture(database);
        string kept = new string('n', 198) + "\U0001F600";

        await Post(fixture, Document(name: kept + "tail.zip"));

        Assert.That((await Row(fixture)).DownloadName, Is.EqualTo(kept));
    }

    /// <summary>Committed observation acknowledges without starting network IO and remains due in a fresh service instance.</summary>
    /// <returns>The asynchronous qualification.</returns>
    [Test, Parallelizable]
    public async Task ObservationCommitDoesNotAwaitFileIoAndPendingSurvivesFreshService() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsAttachmentSourceHandler source = new();
        using TeamsRoutingFixture fixture = Fixture(database, source);
        long id = await Post(fixture, Document());
        TeamsAttachmentCapture pending = await Row(fixture);
        Assert.Multiple(() => { Assert.That(id, Is.GreaterThan(0)); Assert.That(pending.State, Is.EqualTo("pending")); Assert.That(source.Requests, Is.Empty); });
        using HttpResponseMessage before = await Content(fixture, id);
        Assert.That(before.StatusCode, Is.EqualTo(HttpStatusCode.Accepted));
        using IServiceScope restarted = fixture.Host.Services.CreateScope();
        Assert.That(await restarted.ServiceProvider.GetRequiredService<TeamsAttachmentCaptureService>().CaptureNextAsync(default), Is.True);
        Assert.That((await Row(fixture)).State, Is.EqualTo("captured"));
        Assert.That(source.Requests.Count, Is.EqualTo(1));
    }

    /// <summary>Embedded PDF, Markdown and ZIP bytes are complete, hashed and recipient-private after consumption.</summary>
    /// <param name="mime">The mime fixture input.</param>
    /// <returns>The asynchronous qualification.</returns>
    [TestCase("application/pdf"), TestCase("text/markdown"), TestCase("application/zip")]
    [Parallelizable]
    public async Task CapturedBytesMatchAndRemainPrivateAfterConsumption(string mime) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = Fixture(database);
        byte[] expected = Encoding.UTF8.GetBytes("raw binary\0 ß "+mime);
        long id = await Post(fixture, Embedded(expected, mime));
        Assert.That(await Service(fixture).CaptureNextAsync(default), Is.True);
        TeamsAttachmentCapture captured = await Row(fixture);
        Assert.Multiple(() => { Assert.That(captured.State, Is.EqualTo("captured")); Assert.That(captured.Size, Is.EqualTo(expected.Length)); Assert.That(captured.Sha256, Is.EqualTo(Convert.ToHexString(SHA256.HashData(expected)).ToLowerInvariant())); });
        using HttpResponseMessage consume = await fixture.Host.Send(HttpMethod.Delete, $"api/messages/{id}", fixture.UserToken(database.RecipientId));
        Assert.That(consume.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        long swept = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        await fixture.ReconcileDeletedMessagesAsync();
        Assert.That((await fixture.Host.Services.GetRequiredService<ITeamsActivityService>().GetAttachmentAsync(database.RecipientId, id, 0)).CaptureDiagnostics.FetchClass, Is.EqualTo("embedded"));
        using HttpResponseMessage response = await Content(fixture, id);
        Assert.Multiple(() => { Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK)); Assert.That(response.Content.Headers.ContentLength, Is.EqualTo(expected.Length)); Assert.That(response.Content.Headers.ContentType!.MediaType, Is.EqualTo(mime)); Assert.That(response.Headers.CacheControl!.NoStore, Is.True); });
        Assert.That(await response.Content.ReadAsByteArrayAsync(), Is.EqualTo(expected));
        using HttpResponseMessage denied = await Content(fixture, id, database.OtherId);
        Assert.That(denied.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        TeamsActivityObservation parent = await database.Entities.Load<TeamsActivityObservation>().ExecuteEntityAsync();
        Assert.That(parent.ExpiresAt, Is.InRange(swept + 30 * 24 * 60 * 60, DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 30 * 24 * 60 * 60));
        await database.Entities.Update<TeamsActivityObservation>().Set(row => row.ExpiresAt == 1L).ExecuteAsync();
        using HttpResponseMessage expired = await Content(fixture, id);
        Assert.That(expired.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(await database.Entities.Load<TeamsAttachmentChunk>(DB.Count()).ExecuteScalarAsync<long>(), Is.Zero);
        Assert.That(await database.Entities.Load<TeamsAttachmentCapture>(DB.Count()).ExecuteScalarAsync<long>(), Is.Zero);
    }

    /// <summary>The hosted loop starts over native Startup and publishes a retained file without a read-triggered fetch.</summary>
    /// <returns>The asynchronous qualification.</returns>
    [Test, Parallelizable]
    public async Task HostedWorkerCapturesCommittedObservation() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = Fixture(database, worker: true);
        long id = await Post(fixture, Embedded([0, 1, 2, 3]));
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
        TeamsAttachmentCapture captured;
        do { await Task.Delay(20, deadline.Token); captured = await Row(fixture); } while (captured.State != "captured");
        Assert.That(captured.MessageId, Is.EqualTo(id));
        Assert.That(captured.Size, Is.EqualTo(4));
    }

    /// <summary>Personal tempauth request preserves escaping and never invokes the native bot credential.</summary>
    /// <returns>The asynchronous qualification.</returns>
    [Test, Parallelizable]
    public async Task PersonalTempauthReadHasNoBearerAndPreservesEscaping() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsAttachmentSourceHandler source = new();
        Mock<IAuthorizationHeaderProvider> auth = new(MockBehavior.Strict);
        using TeamsRoutingFixture fixture = Fixture(database, source, auth: auth);
        await Post(fixture, Document());
        await Service(fixture).CaptureNextAsync(default);
        Assert.That((await Row(fixture)).State, Is.EqualTo("captured"));
        Assert.That(source.Requests.Single(), Is.EqualTo((DocumentUrl, false)));
        auth.VerifyNoOtherCalls();
    }

    /// <summary>Each capture authority sends through its qualified streaming HTTP service.</summary>
    /// <param name="inline">Whether the source uses native inline authentication.</param>
    /// <returns>The asynchronous qualification.</returns>
    [TestCase(false), TestCase(true), Parallelizable]
    public async Task CaptureUsesQualifiedHttpServiceWithExplicitHeaderBudget(bool inline) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        Mock<IHttpService> http = new(MockBehavior.Strict);
        string url = inline ? TeamsWebhookFixture.ServiceUrl + "v3/attachments/image1/views/original" : DocumentUrl;
        http.Setup(service => service.Send<HttpResponseMessage>(It.IsAny<HttpRequestMessage>(), It.IsAny<HttpOptions>()))
            .Returns((HttpRequestMessage request, HttpOptions settings) => {
                Assert.Multiple(() => {
                    Assert.That(request.Method, Is.EqualTo(HttpMethod.Get));
                    Assert.That(request.RequestUri!.OriginalString, Is.EqualTo(url));
                    Assert.That(settings.CompletionOption, Is.EqualTo(HttpCompletionOption.ResponseHeadersRead));
                    Assert.That(settings.FollowRedirects, Is.False);
                    Assert.That(request.Options.TryGetValue(new HttpRequestOptionsKey<CancellationToken>("TeamsRequestBudget"), out CancellationToken token) && token.CanBeCanceled, Is.True);
                });
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([0, 255, 7]) });
            });
        using TeamsRoutingFixture fixture = Fixture(database, configure: services =>
            services.AddKeyedSingleton(inline ? "TeamsAttachmentInline" : "TeamsAttachmentFile", http.Object));
        await Post(fixture, inline ? new Dictionary<string, object> { ["contentType"] = "image/png", ["contentUrl"] = url } : Document());
        await Service(fixture).CaptureNextAsync(default);
        Assert.That((await Row(fixture)).State, Is.EqualTo("captured"));
        http.Verify(service => service.Send<HttpResponseMessage>(It.IsAny<HttpRequestMessage>(), It.IsAny<HttpOptions>()), Times.Once);
    }

    /// <summary>Header cancellation reaches native token acquisition before the source handler.</summary>
    /// <returns>The asynchronous qualification.</returns>
    [Test, Parallelizable]
    public async Task InlineHeaderBudgetCancelsTokenAcquisitionBeforeProviderRead() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsAttachmentSourceHandler source = new();
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Mock<IAuthorizationHeaderProvider> auth = new(MockBehavior.Strict);
        auth.Setup(provider => provider.CreateAuthorizationHeaderForAppAsync("https://api.botframework.com/.default", It.IsAny<AuthorizationHeaderProviderOptions>(), It.IsAny<CancellationToken>()))
            .Returns(async (string _, AuthorizationHeaderProviderOptions _, CancellationToken token) => {
                entered.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                return "Bearer must-not-reach-source";
            });
        using TeamsRoutingFixture fixture = Fixture(database, source, auth: auth);
        await Post(fixture, new Dictionary<string, object> { ["contentType"] = "image/png", ["contentUrl"] = TeamsWebhookFixture.ServiceUrl + "v3/attachments/image1/views/original" });
        using CancellationTokenSource budget = new();
        Task capture = Service(fixture).CaptureNextAsync(budget.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        budget.Cancel();
        await capture.WaitAsync(TimeSpan.FromSeconds(1));
        TeamsAttachmentCapture row = await Row(fixture);
        Assert.Multiple(() => {
            Assert.That(source.Requests, Is.Empty);
            Assert.That(row.Reason, Is.EqualTo("timeout"));
        });
    }

    /// <summary>Native bot credentials apply to qualified canonical inline paths, and an unsafe redirect is refused before send.</summary>
    /// <returns>The asynchronous qualification.</returns>
    [Test, Parallelizable]
    public async Task InlineBotTokenNeverLeavesSignedServicePath() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsAttachmentSourceHandler source = new();
        source.Respond = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new Uri("https://evil.example/collect") } });
        Mock<IAuthorizationHeaderProvider> auth = new(MockBehavior.Strict);
        auth.Setup(provider => provider.CreateAuthorizationHeaderForAppAsync("https://api.botframework.com/.default", It.IsAny<AuthorizationHeaderProviderOptions>(), It.IsAny<CancellationToken>())).ReturnsAsync("Bearer synthetic-inline-token");
        using TeamsRoutingFixture fixture = Fixture(database, source, auth: auth);
        string url = TeamsWebhookFixture.ServiceUrl + "v3/attachments/image1/views/original";
        await Post(fixture, new Dictionary<string, object> { ["contentType"] = "image/png", ["contentUrl"] = url });
        await Service(fixture).CaptureNextAsync(default);
        Assert.Multiple(() => { Assert.That(source.Requests.Single(), Is.EqualTo((url, true))); Assert.That(source.Requests.Count, Is.EqualTo(1)); });
        Assert.That((await Row(fixture)).Reason, Is.EqualTo("unqualified-redirect"));
    }

    /// <summary>Unsupported and overflow descriptors retain their native indexes and explicit outcomes.</summary>
    /// <returns>The asynchronous qualification.</returns>
    [Test, Parallelizable]
    public async Task NativeIndexAndRawSurviveUnsupportedAndEleventhFile() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = Fixture(database);
        object[] descriptors = new object[] { new Dictionary<string, object> { ["contentType"] = "text/html", ["content"] = "<img src='https://arbitrary.invalid/a'>" } }
            .Concat(Enumerable.Range(0, 11).Select(_ => Document())).ToArray();
        long id = await Post(fixture, descriptors);
        List<TeamsAttachmentCapture> rows = new();
        await foreach (TeamsAttachmentCapture row in database.Entities.Load<TeamsAttachmentCapture>().OrderBy(row => row.NativeIndex).ExecuteEntitiesAsync()) rows.Add(row);
        Assert.Multiple(() => { Assert.That(rows.Count, Is.EqualTo(12)); Assert.That(rows[0].Reason, Is.EqualTo("non-file")); Assert.That(rows[10].State, Is.EqualTo("pending")); Assert.That(rows[11].Reason, Is.EqualTo("count-limit")); Assert.That(rows.Select(row => row.NativeIndex), Is.EqualTo(Enumerable.Range(0, 12))); });
        Assert.That((await database.Entities.Load<TeamsActivityObservation>().ExecuteEntityAsync()).RawActivity, Does.Contain((byte)'<'));
        using HttpResponseMessage unavailable = await Content(fixture, id, index: 11);
        Assert.That(unavailable.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        Assert.That(await unavailable.Content.ReadAsStringAsync(), Does.Contain("count-limit"));
    }

    /// <summary>Unsafe initial URLs never reach an injected provider or trigger a credential fallback.</summary>
    /// <param name="url">The url fixture input.</param>
    /// <param name="reason">The reason fixture input.</param>
    /// <returns>The asynchronous qualification.</returns>
    [TestCase("https://tenant.sharepoint.com/a", "auth-unavailable")]
    [TestCase("https://tenant.sharepoint.com.evil.example/a?tempauth=x", "unqualified-host")]
    [TestCase("http://tenant.sharepoint.com/a?tempauth=x", "unqualified-host")]
    [TestCase("https://127.0.0.1/a?tempauth=x", "unqualified-host")]
    [TestCase("https://u@tenant.sharepoint.com/a?tempauth=x", "unqualified-host")]
    [TestCase("https://tenant.sharepoint.com:8443/a?tempauth=x", "unqualified-host")]
    [TestCase("https://tenant.sharepoint.com/a?tempauth=x#frag", "unqualified-host")]
    [Parallelizable]
    public async Task UnsafeInitialDestinationIsExplicit(string url, string reason) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsAttachmentSourceHandler source = new();
        using TeamsRoutingFixture fixture = Fixture(database, source);
        await Post(fixture, Document(url));
        Assert.That(await Service(fixture).CaptureNextAsync(default), Is.False);
        TeamsAttachmentCapture row = await Row(fixture);
        Assert.Multiple(() => { Assert.That(row.State, Is.EqualTo("unavailable")); Assert.That(row.Reason, Is.EqualTo(reason)); Assert.That(source.Requests, Is.Empty); });
    }

    /// <summary>Qualified tokenless storage redirects never copy the initial query capability to the next URL.</summary>
    /// <param name="next">The next fixture input.</param>
    /// <param name="allowed">The allowed fixture input.</param>
    /// <returns>The asynchronous qualification.</returns>
    [TestCase("https://storage.files.1drv.com/file?other=own", true)]
    [TestCase("https://tenant.sharepointonline.com/file", true)]
    [TestCase("https://tenant.sharepoint.com/file", true)]
    [TestCase("https://evil.example/file", false)]
    [TestCase("http://tenant.sharepoint.com/file", false)]
    [TestCase("https://tenant.sharepoint.com.evil.example/file", false)]
    [Parallelizable]
    public async Task RedirectDestinationQualification(string next, bool allowed) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsAttachmentSourceHandler source = new();
        source.Respond = (_, _) => Task.FromResult(source.Requests.Count == 1 ? new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new Uri(next) } } : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([4, 5]) });
        using TeamsRoutingFixture fixture = Fixture(database, source);
        await Post(fixture, Document());
        await Service(fixture).CaptureNextAsync(default);
        TeamsAttachmentCapture row = await Row(fixture);
        Assert.That(row.State, Is.EqualTo(allowed ? "captured" : "unavailable"));
        Assert.That(source.Requests.Count, Is.EqualTo(allowed ? 2 : 1));
        if (allowed) Assert.That(source.Requests.Last(), Is.EqualTo((next, false)));
        else Assert.That(row.Reason, Is.EqualTo("unqualified-redirect"));
    }

    /// <summary>Provider failure retries are bounded, while definitive denial and encoding failures are terminal.</summary>
    /// <param name="status">The status fixture input.</param>
    /// <param name="attempts">The attempts fixture input.</param>
    /// <param name="reason">The reason fixture input.</param>
    /// <returns>The asynchronous qualification.</returns>
    [TestCase(503, 2, "source-error"), TestCase(429, 2, "source-error"), TestCase(403, 1, "source-denied"), TestCase(404, 1, "source-error")]
    [Parallelizable]
    public async Task SafeGetRetriesAreBounded(int status, int attempts, string reason) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsAttachmentSourceHandler source = new();
        source.Respond = (_, _) => Task.FromResult(new HttpResponseMessage((HttpStatusCode)status));
        using TeamsRoutingFixture fixture = Fixture(database, source);
        await Post(fixture, Document());
        for (int attempt = 0; attempt < 4; attempt++) {
            await database.Entities.Update<TeamsAttachmentCapture>().Set(row => row.DueAt == 0L).ExecuteAsync();
            await Service(fixture).CaptureNextAsync(default);
        }
        TeamsAttachmentCapture row = await Row(fixture);
        Assert.Multiple(() => { Assert.That(row.State, Is.EqualTo("unavailable")); Assert.That(row.Reason, Is.EqualTo(reason)); Assert.That(row.Attempts, Is.EqualTo(attempts)); Assert.That(row.SourceStatus, Is.EqualTo(status)); Assert.That(source.Requests.Count, Is.EqualTo(attempts)); });
    }

    /// <summary>Partial provider bytes and malformed lengths never become readable complete snapshots.</summary>
    /// <param name="scenario">The scenario fixture input.</param>
    /// <returns>The asynchronous qualification.</returns>
    [TestCase("interrupt"), TestCase("length"), TestCase("encoding"), TestCase("declared-over")]
    [Parallelizable]
    public async Task PartialChunksNeverPublish(string scenario) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsAttachmentSourceHandler source = new();
        source.Respond = (_, _) => {
            HttpResponseMessage response = new(HttpStatusCode.OK) { Content = new StreamContent(new TeamsGeneratedStream(2 * TeamsAttachmentCaptureService.ChunkBytes, scenario == "interrupt" ? TeamsAttachmentCaptureService.ChunkBytes : long.MaxValue)) };
            if (scenario == "length") response.Content.Headers.ContentLength = 9;
            if (scenario == "encoding") response.Content.Headers.ContentEncoding.Add("gzip");
            if (scenario == "declared-over") response.Content.Headers.ContentLength = TeamsAttachmentCaptureService.MaxBytes + 1;
            return Task.FromResult(response);
        };
        using TeamsRoutingFixture fixture = Fixture(database, source);
        long id = await Post(fixture, Document());
        await Service(fixture).CaptureNextAsync(default);
        if (scenario == "interrupt") {
            await database.Entities.Update<TeamsAttachmentCapture>().Set(row => row.DueAt == 0L).ExecuteAsync();
            await Service(fixture).CaptureNextAsync(default);
        }
        Assert.That((await Row(fixture)).State, Is.EqualTo("unavailable"));
        Assert.That(await database.Entities.Load<TeamsAttachmentChunk>(DB.Count()).ExecuteScalarAsync<long>(), Is.Zero);
        using HttpResponseMessage response = await Content(fixture, id);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
    }

    /// <summary>Exactly the local byte cap succeeds with bounded chunks, and one additional byte fails without truncation.</summary>
    /// <param name="length">The length fixture input.</param>
    /// <param name="captured">The captured fixture input.</param>
    /// <returns>The asynchronous qualification.</returns>
    [TestCase(100_000_000L, true), TestCase(100_000_001L, false)]
    [Parallelizable]
    public async Task HundredMillionByteBoundaryIsMeasured(long length, bool captured) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsAttachmentSourceHandler source = new();
        source.Respond = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new TeamsGeneratedStream(length)) });
        using TeamsRoutingFixture fixture = Fixture(database, source);
        await Post(fixture, Document());
        await Service(fixture).CaptureNextAsync(default);
        TeamsAttachmentCapture row = await Row(fixture);
        Assert.That(row.State, Is.EqualTo(captured ? "captured" : "unavailable"));
        long measured = 0;
        await foreach (TeamsAttachmentChunk chunk in database.Entities.Load<TeamsAttachmentChunk>().ExecuteEntitiesAsync()) {
            Assert.That(chunk.Bytes.Length, Is.InRange(1, TeamsAttachmentCaptureService.ChunkBytes));
            measured += chunk.Bytes.Length;
        }
        Assert.That(measured, Is.EqualTo(captured ? length : 0));
        if (captured) Assert.That(row.Size, Is.EqualTo(length));
        else Assert.That(row.Reason, Is.EqualTo("size-limit"));
    }

    /// <summary>Restart reconciliation seeds retained step1 raw once, with no later mutation of completed bytes.</summary>
    /// <returns>The asynchronous qualification.</returns>
    [Test, Parallelizable]
    public async Task ReconcileSeedsRetainedRawOnceAndCapturedBytesAreImmutable() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = Fixture(database);
        long id = await Post(fixture, Embedded([7, 8, 9]));
        await database.Entities.Delete<TeamsAttachmentCapture>().ExecuteAsync();
        await database.Entities.Update<TeamsActivityObservation>().Set(row => row.AttachmentCapturesSeeded == false).ExecuteAsync();
        await Service(fixture).ReconcileAsync(default);
        Assert.That((await Row(fixture)).State, Is.EqualTo("pending"));
        await Service(fixture).CaptureNextAsync(default);
        TeamsAttachmentCapture captured = await Row(fixture);
        await Service(fixture).ReconcileAsync(default);
        Assert.That(await Service(fixture).CaptureNextAsync(default), Is.False);
        Assert.That((await Row(fixture)).AttemptId, Is.EqualTo(captured.AttemptId));
        Assert.That(await database.Entities.Load<TeamsAttachmentCapture>(DB.Count()).ExecuteScalarAsync<long>(), Is.EqualTo(1));
        Assert.That(captured.MessageId, Is.EqualTo(id));
    }

    /// <summary>Expired parents cannot authorize an otherwise successful in-flight publication.</summary>
    /// <returns>The asynchronous qualification.</returns>
    [Test, Parallelizable]
    public async Task ExpiryDuringCaptureCannotPublish() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsAttachmentSourceHandler source = new();
        source.Respond = async (_, _) => {
            await database.Entities.Update<TeamsActivityObservation>().Set(row => row.ExpiresAt == 1L).ExecuteAsync();
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([4, 5, 6]) };
        };
        using TeamsRoutingFixture fixture = Fixture(database, source);
        long id = await Post(fixture, Document());
        await Service(fixture).CaptureNextAsync(default);
        Assert.That(source.Requests.Count, Is.EqualTo(1));
        Assert.That((await Row(fixture)).State, Is.Not.EqualTo("captured"));
        Assert.That(await database.Entities.Load<TeamsAttachmentChunk>(DB.Count()).ExecuteScalarAsync<long>(), Is.Zero);
        using HttpResponseMessage expired = await Content(fixture, id);
        Assert.That(expired.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }



    /// <summary>Explicit embedded content bytes use the retained file route while safe content discloses the omission.</summary>
    /// <returns>The asynchronous qualification.</returns>
    [Test, Parallelizable]
    public async Task EmbeddedContentBytesStayPrivateAndDownloadExactly() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = Fixture(database);
        byte[] bytes = Encoding.UTF8.GetBytes("private encoded file sentinel");
        string encoded = Convert.ToBase64String(bytes);
        long id = await Post(fixture, new Dictionary<string, object> { ["name"] = "bytes.md", ["contentType"] = "text/markdown",
            ["content"] = new Dictionary<string, object> { ["encoding"] = "base64", ["data"] = encoded } });
        await Service(fixture).CaptureNextAsync(default);
        using HttpResponseMessage detail = await fixture.Host.Send(HttpMethod.Get, $"api/messages/{id}/teams/activity", fixture.UserToken(database.RecipientId));
        string publicBody = await detail.Content.ReadAsStringAsync();
        Assert.Multiple(() => { Assert.That(detail.StatusCode, Is.EqualTo(HttpStatusCode.OK)); Assert.That(publicBody, Does.Contain("private-file-bytes").And.Not.Contain(encoded)); });
        using HttpResponseMessage response = await Content(fixture, id);
        Assert.That(await response.Content.ReadAsByteArrayAsync(), Is.EqualTo(bytes));
        Assert.That(Encoding.UTF8.GetString((await database.Entities.Load<TeamsActivityObservation>().ExecuteEntityAsync()).RawActivity), Does.Contain(encoded));
    }

    /// <summary>An image URL is not an inline Bot API credential audience merely because it shares a service origin.</summary>
    /// <param name="url">The url fixture input.</param>
    /// <returns>The asynchronous qualification.</returns>
    [TestCase("https://smba.trafficmanager.net/emea/not-an-image")]
    [TestCase("https://smba.trafficmanager.net/emea/../outside/v3/attachments/id/views/original")]
    [TestCase("https://evil.example/emea/v3/attachments/id/views/original")]
    [Parallelizable]
    public async Task ArbitraryImagesNeverAcquireBotToken(string url) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsAttachmentSourceHandler source = new();
        using TeamsRoutingFixture fixture = Fixture(database, source);
        await Post(fixture, new Dictionary<string, object> { ["contentType"] = "image/png", ["contentUrl"] = url });
        Assert.That((await Row(fixture)).State, Is.EqualTo("unavailable"));
        Assert.That(await Service(fixture).CaptureNextAsync(default), Is.False);
        Assert.That(source.Requests, Is.Empty);
    }

    /// <summary>An expired observation cannot fall back to a separately retained original reply origin.</summary>
    /// <returns>The asynchronous qualification.</returns>
    [Test, Parallelizable]
    public async Task GetActivity_ExpiredObservationWithLiveOrigin_ReturnsNotFound() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = Fixture(database);
        long id = await Post(fixture, Embedded([1, 2, 3]));
        TeamsActivityObservation observation = await database.Entities.Load<TeamsActivityObservation>().ExecuteEntityAsync();
        TeamsMessageOrigin origin = await database.Entities.Load<TeamsMessageOrigin>().ExecuteEntityAsync();
        Assert.Multiple(() => { Assert.That(observation.Replyable, Is.True); Assert.That(origin.MessageId, Is.EqualTo(id)); Assert.That(origin.ExpiresAt, Is.Null); });
        await database.Entities.Update<TeamsActivityObservation>().Set(row => row.ExpiresAt == 1L).ExecuteAsync();
        using HttpResponseMessage response = await fixture.Host.Send(HttpMethod.Get, $"api/messages/{id}/teams/activity", fixture.UserToken(database.RecipientId));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(await database.Entities.Load<TeamsActivityObservation>(DB.Count()).ExecuteScalarAsync<long>(), Is.Zero);
        Assert.That(await database.Entities.Load<TeamsMessageOrigin>(DB.Count()).ExecuteScalarAsync<long>(), Is.EqualTo(1));
    }

    /// <summary>A live claim cannot be duplicated, and an expired older attempt cannot replace the reclaimed snapshot.</summary>
    /// <returns>The asynchronous qualification.</returns>
    [Test, Parallelizable]
    public async Task ConcurrentClaimAndStaleAttemptPublishOneImmutableSnapshot() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsAttachmentSourceHandler source = new();
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        source.Respond = async (_, ct) => {
            if (source.Requests.Count == 1) {
                entered.SetResult();
                await release.Task.WaitAsync(ct);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 1, 1]) };
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([9, 9]) };
        };
        using TeamsRoutingFixture fixture = Fixture(database, source);
        long id = await Post(fixture, Document());
        Task<bool> first = Service(fixture).CaptureNextAsync(default);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        TeamsAttachmentCapture active = await Row(fixture);
        Assert.That(active.State, Is.EqualTo("capturing"));
        Assert.That(await Service(fixture).CaptureNextAsync(default), Is.False);
        using HttpResponseMessage pending = await Content(fixture, id);
        Assert.That(pending.StatusCode, Is.EqualTo(HttpStatusCode.Accepted));
        await database.Entities.Update<TeamsAttachmentCapture>().Set(row => row.LeaseUntil == 0L).ExecuteAsync();
        Assert.That(await Service(fixture).CaptureNextAsync(default), Is.True);
        TeamsAttachmentCapture completed = await Row(fixture);
        Assert.That(completed.State, Is.EqualTo("captured"));
        Assert.That(completed.AttemptId, Is.Not.EqualTo(active.AttemptId));
        release.SetResult();
        await first;
        TeamsAttachmentCapture final = await Row(fixture);
        Assert.Multiple(() => { Assert.That(final.AttemptId, Is.EqualTo(completed.AttemptId)); Assert.That(final.Sha256, Is.EqualTo(completed.Sha256)); Assert.That(final.Attempts, Is.EqualTo(2)); Assert.That(source.Requests.Count, Is.EqualTo(2)); });
        using HttpResponseMessage bytes = await Content(fixture, id);
        Assert.That(await bytes.Content.ReadAsByteArrayAsync(), Is.EqualTo(new byte[] { 9, 9 }));
        Assert.That(await database.Entities.Load<TeamsAttachmentChunk>(DB.Count()).ExecuteScalarAsync<long>(), Is.EqualTo(1));
    }

    /// <summary>Crash recovery deletes isolated abandoned chunks and counts the abandoned read against the two-attempt bound.</summary>
    /// <param name="attempts">The attempts fixture input.</param>
    /// <param name="expected">The expected fixture input.</param>
    /// <param name="calls">The calls fixture input.</param>
    /// <returns>The asynchronous qualification.</returns>
    [TestCase(1, "captured", 1), TestCase(2, "unavailable", 0)]
    [Parallelizable]
    public async Task CrashReclaimedAttemptsStayBounded(int attempts, string expected, int calls) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsAttachmentSourceHandler source = new();
        using TeamsRoutingFixture fixture = Fixture(database, source);
        long id = await Post(fixture, Document());
        await database.Entities.Update<TeamsAttachmentCapture>().Set(row => row.State == "capturing", row => row.AttemptId == "crashed", row => row.Attempts == attempts, row => row.LeaseUntil == 0L).ExecuteAsync();
        await database.Entities.Insert<TeamsAttachmentChunk>().Columns(chunk => chunk.Key, chunk => chunk.MessageId, chunk => chunk.NativeIndex, chunk => chunk.AttemptId, chunk => chunk.Ordinal, chunk => chunk.Bytes)
            .Values($"{id}:0:crashed:0", id, 0, "crashed", 0, new byte[] { 5, 6, 7 }).ExecuteAsync();
        await Service(fixture).CaptureNextAsync(default);
        Assert.That((await Row(fixture)).State, Is.EqualTo(expected));
        Assert.That(source.Requests.Count, Is.EqualTo(calls));
        Assert.That(await database.Entities.Load<TeamsAttachmentChunk>(DB.Count()).Where(chunk => chunk.AttemptId == "crashed").ExecuteScalarAsync<long>(), Is.Zero);
        Assert.That(await Service(fixture).CaptureNextAsync(default), Is.False);
    }

    /// <summary>Actual Retry-After controls the durable due time instead of immediate request repetition.</summary>
    /// <returns>The asynchronous qualification.</returns>
    [Test, Parallelizable]
    public async Task ActualRetryAfterIsHonored() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsAttachmentSourceHandler source = new();
        source.Respond = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Headers = { RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(120)) } });
        using TeamsRoutingFixture fixture = Fixture(database, source);
        await Post(fixture, Document());
        long start = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        await Service(fixture).CaptureNextAsync(default);
        TeamsAttachmentCapture pending = await Row(fixture);
        Assert.Multiple(() => { Assert.That(pending.State, Is.EqualTo("pending")); Assert.That(pending.SourceStatus, Is.EqualTo(429)); Assert.That(pending.DueAt, Is.GreaterThanOrEqualTo(start + 120)); });
        Assert.That(await Service(fixture).CaptureNextAsync(default), Is.False);
        Assert.That(source.Requests.Count, Is.EqualTo(1));
    }

    /// <summary>Cancellation is visible as a bounded safe-read retry, never a completed byte result.</summary>
    /// <returns>The asynchronous qualification.</returns>
    [Test, Parallelizable]
    public async Task TimeoutUsesTwoAttemptsAndLeavesNoChunks() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsAttachmentSourceHandler source = new();
        source.Respond = (_, ct) => {
            Assert.That(ct.CanBeCanceled, Is.True);
            throw new OperationCanceledException(ct);
        };
        using TeamsRoutingFixture fixture = Fixture(database, source);
        await Post(fixture, Document());
        await Service(fixture).CaptureNextAsync(default);
        Assert.That((await Row(fixture)).State, Is.EqualTo("pending"));
        await database.Entities.Update<TeamsAttachmentCapture>().Set(row => row.DueAt == 0L).ExecuteAsync();
        await Service(fixture).CaptureNextAsync(default);
        TeamsAttachmentCapture final = await Row(fixture);
        Assert.Multiple(() => { Assert.That(final.State, Is.EqualTo("unavailable")); Assert.That(final.Reason, Is.EqualTo("timeout")); Assert.That(final.Attempts, Is.EqualTo(2)); Assert.That(source.Requests.Count, Is.EqualTo(2)); });
        Assert.That(await database.Entities.Load<TeamsAttachmentChunk>(DB.Count()).ExecuteScalarAsync<long>(), Is.Zero);
    }

    /// <summary>Revoked current transport authority prevents even starting a private source read.</summary>
    /// <param name="changed">The changed fixture input.</param>
    /// <returns>The asynchronous qualification.</returns>
    [TestCase("recipient"), TestCase("bot"), TestCase("tenant")]
    [Parallelizable]
    public async Task CurrentAuthorityIsRecheckedBeforeClaim(string changed) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsAttachmentSourceHandler source = new();
        using TeamsRoutingFixture fixture = Fixture(database, source);
        long id = await Post(fixture, Document());
        if (changed == "recipient") await database.Entities.Update<Backend.Models.Users.User>().Set(user => user.Enabled == false).Where(user => user.Id == database.RecipientId).ExecuteAsync();
        if (changed == "bot") await database.Entities.Update<TeamsActivityObservation>().Set(row => row.BotAppId == "another-bot").ExecuteAsync();
        if (changed == "tenant") await database.Entities.Update<TeamsActivityObservation>().Set(row => row.TenantId == "invalid-tenant").ExecuteAsync();
        await Service(fixture).CaptureNextAsync(default);
        Assert.That((await Row(fixture)).State, Is.EqualTo("unavailable"));
        Assert.That((await Row(fixture)).Reason, Is.EqualTo("authority-unavailable"));
        Assert.That(source.Requests, Is.Empty);
        using HttpResponseMessage response = await Content(fixture, id);
        Assert.That(response.StatusCode, Is.Not.EqualTo(HttpStatusCode.OK));
    }

    /// <summary>Public destination classification excludes private and special-use network addresses.</summary>
    /// <param name="address">The address fixture input.</param>
    /// <param name="expected">The expected fixture input.</param>
    [TestCase("127.0.0.1", false), TestCase("10.1.1.1", false), TestCase("172.16.0.1", false), TestCase("192.168.0.1", false)]
    [TestCase("169.254.169.254", false), TestCase("100.64.0.1", false), TestCase("224.0.0.1", false), TestCase("::1", false)]
    [TestCase("fc00::1", false), TestCase("fe80::1", false), TestCase("::ffff:127.0.0.1", false)]
    [TestCase("8.8.8.8", true), TestCase("2606:4700:4700::1111", true)]
    [Parallelizable]
    public void UnsafeAddressCannotBeConnected(string address, bool expected) => Assert.That(TeamsAttachmentNetwork.IsPublic(IPAddress.Parse(address)), Is.EqualTo(expected));

    static HttpResponseMessage FileOAuthResponse(HttpRequestMessage request) {
        if (request.Method == HttpMethod.Post) {
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"access_token\":\"private-file-bearer\",\"token_type\":\"Bearer\",\"expires_in\":3600}", Encoding.UTF8, "application/json") };
        }
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"tenant_discovery_endpoint\":\"https://login.microsoftonline.com/11111111-1111-1111-1111-111111111111/v2.0/.well-known/openid-configuration\",\"metadata\":[],\"authorization_endpoint\":\"https://login.microsoftonline.com/11111111-1111-1111-1111-111111111111/oauth2/v2.0/authorize\",\"token_endpoint\":\"https://login.microsoftonline.com/11111111-1111-1111-1111-111111111111/oauth2/v2.0/token\",\"issuer\":\"https://login.microsoftonline.com/11111111-1111-1111-1111-111111111111/v2.0\"}".Replace("11111111-1111-1111-1111-111111111111", request.RequestUri!.AbsolutePath.Split('/')[1]), Encoding.UTF8, "application/json") };
    }

    /// <summary>Federated configuration rejects blank and relative paths without reading assertions.</summary>
    /// <param name="path">The invalid configured path.</param>
    [TestCase(""), TestCase(" "), TestCase("relative")]
    public void FileFicSettingRequiresAbsolutePath(string path) {
        Assert.Throws<InvalidOperationException>(() => new TeamsRoutingOptions(new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Teams:Enabled"] = "true", ["AZURE_FEDERATED_TOKEN_FILE"] = path }).Build()));
    }

    /// <summary>Native federation exchanges the same bot assertion and publishes bounded personal bytes.</summary>
    /// <param name="redirect">The optional redirect host.</param>
    /// <param name="fallbackTenant">Whether the descriptor omits its tenant.</param>
    /// <returns>The asynchronous qualification.</returns>
    [TestCase(null, false), TestCase("tenant.sharepoint.com", false), TestCase("other.sharepoint.com", false), TestCase(null, true)]
    [Parallelizable]
    public async Task FileFicExchangeUsesSameBotTenantAndHostWithoutSecret(string? redirect, bool fallbackTenant) {
        string path = Path.GetTempFileName();
        try {
            await File.WriteAllTextAsync(path, "private-projected-assertion");
            using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
            using TeamsAttachmentSourceHandler oauth = new();
            using TeamsAttachmentSourceHandler file = new();
            List<string> forms = new();
            string selectedTenant = fallbackTenant ? TeamsWebhookFixture.TenantId : "11111111-1111-1111-1111-111111111111";
            oauth.Respond = async (request, _) => {
                if (request.Method == HttpMethod.Post) {
                    forms.Add(await request.Content!.ReadAsStringAsync());
                    Assert.That(request.RequestUri!.AbsolutePath, Does.StartWith("/" + (forms.Count == 1 ? selectedTenant : "22222222-2222-2222-2222-222222222222") + "/"));
                    return FileOAuthResponse(request);
                }
                return FileOAuthResponse(request);
            };
            file.Respond = (request, _) => {
                Assert.That(request.Headers.Authorization?.ToString(), Is.EqualTo("Bearer private-file-bearer"));
                if (redirect != null && file.Requests.Count == 1)
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new Uri("https://" + redirect + "/redirected") } });
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) });
            };
            using TeamsRoutingFixture fixture = new(database, overrides: new Dictionary<string, string?> { ["AZURE_FEDERATED_TOKEN_FILE"] = path }, configureServices: services => {
                services.Configure<HttpClientFactoryOptions>("TeamsFileTokens", options => options.HttpMessageHandlerBuilderActions.Add(builder => builder.PrimaryHandler = oauth));
                services.Configure<HttpClientFactoryOptions>("TeamsAttachmentFile", options => options.HttpMessageHandlerBuilderActions.Add(builder => builder.PrimaryHandler = file));
            });
            Dictionary<string, object> descriptor = (Dictionary<string, object>)Document("https://tenant.sharepoint.com/a");
            if (!fallbackTenant) ((Dictionary<string, object>)descriptor["content"])["tenantId"] = selectedTenant;
            long id = await Post(fixture, descriptor);
            Assert.That((await Row(fixture)).State, Is.EqualTo("pending"));
            Assert.That(oauth.Requests, Is.Empty);
            ITeamsActivityService messages = fixture.Host.Services.GetRequiredService<ITeamsActivityService>();
            TeamsAttachmentMetadata pending = await messages.GetAttachmentAsync(database.RecipientId, id, 0);
            Assert.Multiple(() => {
                Assert.That(pending.Availability, Is.EqualTo("pending"));
                Assert.That(pending.CaptureDiagnostics.NonemptyTempauth, Is.False);
                Assert.That(pending.CaptureDiagnostics.QualifiedDownloadHost, Is.True);
                Assert.That(pending.CaptureDiagnostics.FetchClass, Is.EqualTo("personal"));
                Assert.That(pending.CaptureDiagnostics.Attempts, Is.Zero);
                Assert.That(pending.CaptureDiagnostics.CapturesSeeded, Is.True);
            });
            Assert.That(oauth.Requests, Is.Empty);
            await Service(fixture).CaptureNextAsync(default);
            Assert.That((await Row(fixture)).State, Is.EqualTo(redirect == "other.sharepoint.com" ? "unavailable" : "captured"));
            Assert.That(file.Requests.Count, Is.EqualTo(redirect == "tenant.sharepoint.com" ? 2 : 1));
            int exchanges = oauth.Requests.Count;
            string stored = Json.WriteString(await Row(fixture));
            TeamsAttachmentMetadata observed = await messages.GetAttachmentAsync(database.RecipientId, id, 0);
            Assert.Multiple(() => {
                Assert.That(observed.CaptureDiagnostics.NonemptyTempauth, Is.False);
                Assert.That(observed.CaptureDiagnostics.FetchClass, Is.EqualTo("personal"));
                Assert.That(observed.CaptureDiagnostics.Attempts, Is.EqualTo(1));
                Assert.That(oauth.Requests.Count, Is.EqualTo(exchanges));
            });
            Assert.That(Json.WriteString(await Row(fixture)), Is.EqualTo(stored));
            if (redirect == "other.sharepoint.com") Assert.That((await Row(fixture)).Reason, Is.EqualTo("unqualified-redirect"));
            await File.WriteAllTextAsync(path, "rotated-private-assertion");
            await fixture.Host.Services.GetRequiredService<TeamsFileTokenService>().GetAsync("second.sharepoint.com", "22222222-2222-2222-2222-222222222222", default);
            Assert.That(Uri.UnescapeDataString(forms.Last()), Does.Contain("rotated-private-assertion"));
            Dictionary<string, string> form = forms.First().Split('&').Select(part => part.Split('=', 2)).ToDictionary(pair => Uri.UnescapeDataString(pair[0]), pair => Uri.UnescapeDataString(pair[1].Replace('+', ' ')));
            Assert.Multiple(() => {
                Assert.That(form["client_id"], Is.EqualTo(TeamsWebhookFixture.ClientId));
                Assert.That(form["grant_type"], Is.EqualTo("client_credentials"));
                Assert.That(form["client_assertion_type"], Is.EqualTo("urn:ietf:params:oauth:client-assertion-type:jwt-bearer"));
                Assert.That(form["client_assertion"], Is.EqualTo("private-projected-assertion"));
                Assert.That(form["scope"], Is.EqualTo("https://tenant.sharepoint.com/.default"));
                Assert.That(form.ContainsKey("client_secret"), Is.False);
            });
        } finally { File.Delete(path); }
    }

    /// <summary>Invalid assertions fail privately and only a supplied capability permits fallback.</summary>
    /// <param name="assertion">The projected assertion failure shape.</param>
    /// <param name="capability">Whether a temporary capability is supplied.</param>
    /// <returns>The asynchronous qualification.</returns>
    [TestCase("missing", false), TestCase("empty", false), TestCase("oversized", false), TestCase("empty", true), TestCase("invalidtenant", false), TestCase("nulltenant", false)]
    [Parallelizable]
    public async Task FileFicAssertionFailureHasOnlyCapabilityFallback(string assertion, bool capability) {
        string path = Path.GetTempFileName();
        try {
            if (assertion == "missing") File.Delete(path);
            else await File.WriteAllTextAsync(path, assertion == "empty" ? " " : assertion.EndsWith("tenant") ? "private-assertion-marker" : new string('x', 65537));
            using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
            using TeamsAttachmentSourceHandler oauth = new();
            using TeamsAttachmentSourceHandler file = new();
            oauth.Respond = (request, _) => Task.FromResult(FileOAuthResponse(request));
            using TeamsRoutingFixture fixture = new(database, overrides: new Dictionary<string, string?> { ["AZURE_FEDERATED_TOKEN_FILE"] = path }, configureServices: services => {
                services.Configure<HttpClientFactoryOptions>("TeamsFileTokens", options => options.HttpMessageHandlerBuilderActions.Add(builder => builder.PrimaryHandler = oauth));
                services.Configure<HttpClientFactoryOptions>("TeamsAttachmentFile", options => options.HttpMessageHandlerBuilderActions.Add(builder => builder.PrimaryHandler = file));
            });
            Dictionary<string, object> descriptor = (Dictionary<string, object>)Document(capability ? DocumentUrl : "https://tenant.sharepoint.com/a");
            if (assertion.EndsWith("tenant")) ((Dictionary<string, object>)descriptor["content"])["tenantId"] = assertion == "nulltenant" ? "private-null-tenant-marker" : "private-invalid-tenant-marker";
            await Post(fixture, descriptor);
            if (assertion == "nulltenant") {
                TeamsActivityObservation observation = await database.Entities.Load<TeamsActivityObservation>().ExecuteEntityAsync();
                string raw = Encoding.UTF8.GetString(observation.RawActivity).Replace("\"private-null-tenant-marker\"", "null");
                Assert.That(raw, Does.Contain("\"tenantId\":null"));
                await database.Entities.Update<TeamsActivityObservation>().Set(item => item.RawActivity == Encoding.UTF8.GetBytes(raw)).ExecuteAsync();
            }
            Assert.That((await Row(fixture)).State, Is.EqualTo("pending"));
            await Service(fixture).CaptureNextAsync(default);
            TeamsAttachmentCapture row = await Row(fixture);
            Assert.That(row.State, Is.EqualTo(capability ? "captured" : "unavailable"));
            Assert.That(row.Attempts, Is.EqualTo(1));
            Assert.That(oauth.Requests.Count(request => request.Uri.Contains("/oauth2/v2.0/token")), Is.Zero);
            Assert.That(file.Requests.Count, Is.EqualTo(capability ? 1 : 0));
            if (capability) Assert.That(file.Requests.Single().Bearer, Is.False);
            else Assert.That(row.Reason, Is.EqualTo("auth-unavailable"));
            InvalidOperationException? error = Assert.ThrowsAsync<InvalidOperationException>(async () => await fixture.Host.Services.GetRequiredService<TeamsFileTokenService>().GetAsync("tenant.sharepoint.com", "invalid-private-tenant", default));
            Assert.That(error!.ToString(), Does.Not.Contain("invalid-private-tenant").And.Not.Contain(path));
        } finally { File.Delete(path); }
    }

    /// <summary>The capture budget cancels native OAuth before any personal file request.</summary>
    /// <returns>The asynchronous qualification.</returns>
    [Test, Parallelizable]
    public async Task FileFicCancellationStopsOAuthBeforeFileRead() {
        string path = Path.GetTempFileName();
        try {
            await File.WriteAllTextAsync(path, "private-projected-assertion");
            using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
            using TeamsAttachmentSourceHandler oauth = new();
            using TeamsAttachmentSourceHandler file = new();
            TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            oauth.Respond = async (_, token) => {
                entered.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                throw new AssertionException("canceled OAuth continued");
            };
            using TeamsRoutingFixture fixture = new(database, overrides: new Dictionary<string, string?> { ["AZURE_FEDERATED_TOKEN_FILE"] = path }, configureServices: services => {
                services.Configure<HttpClientFactoryOptions>("TeamsFileTokens", options => options.HttpMessageHandlerBuilderActions.Add(builder => builder.PrimaryHandler = oauth));
                services.Configure<HttpClientFactoryOptions>("TeamsAttachmentFile", options => options.HttpMessageHandlerBuilderActions.Add(builder => builder.PrimaryHandler = file));
            });
            await Post(fixture, Document("https://tenant.sharepoint.com/a"));
            using CancellationTokenSource budget = new();
            Task capture = Service(fixture).CaptureNextAsync(budget.Token);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            budget.Cancel();
            await capture.WaitAsync(TimeSpan.FromSeconds(2));
            TeamsAttachmentCapture row = await Row(fixture);
            Assert.That(row.State, Is.EqualTo("pending"));
            Assert.That(row.Reason, Is.EqualTo("timeout"));
            Assert.That(row.Attempts, Is.EqualTo(1));
            Assert.That(file.Requests, Is.Empty);
            Assert.That(await database.Entities.Load<TeamsAttachmentChunk>(DB.Count()).ExecuteScalarAsync<long>(), Is.Zero);
        } finally { File.Delete(path); }
    }

    /// <summary>Recipient diagnostics classify retained URL shapes without invoking a provider.</summary>
    /// <param name="url">The retained source fixture.</param>
    /// <param name="qualified">The expected host qualification.</param>
    /// <param name="tempauth">The expected decoded authentication flag.</param>
    /// <returns>The asynchronous qualification.</returns>
    [TestCase("https://tenant.sharepoint.com/a", true, false)]
    [TestCase("https://tenant.sharepoint.com/a?tempauth=", true, false)]
    [TestCase("https://tenant.sharepoint.com/a?tempauth=%20", true, false)]
    [TestCase("https://tenant.sharepoint.com/a?%54EMPauth=private-capability-marker", true, true)]
    [TestCase("https://evil.example/a?tempauth=private-capability-marker", false, true)]
    [TestCase("", false, null)]
    [TestCase("not-an-absolute-uri", false, null)]
    [Parallelizable]
    public async Task CaptureDiagnosticsClassifiesOriginalWithoutIo(string url, bool qualified, bool? tempauth) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsAttachmentSourceHandler source = new();
        source.Respond = (_, _) => throw new AssertionException("diagnostic read invoked provider");
        using TeamsRoutingFixture fixture = Fixture(database, source);
        long id = await Post(fixture, Document(url));
        string before = Json.WriteString(await Row(fixture));
        ITeamsActivityService messages = fixture.Host.Services.GetRequiredService<ITeamsActivityService>();
        TeamsAttachmentMetadata item = await messages.GetAttachmentAsync(database.RecipientId, id, 0);
        TeamsAttachmentCaptureDiagnostics diagnostic = item.CaptureDiagnostics;
        using HttpResponseMessage response = await fixture.Host.Send(HttpMethod.Get, $"api/messages/{id}/teams/attachments/0", fixture.UserToken(database.RecipientId));
        string serialized = await response.Content.ReadAsStringAsync();
        Assert.Multiple(() => {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(diagnostic.PersonalConversation && diagnostic.DownloadInfoDescriptor && diagnostic.DownloadUrlPresent, Is.True);
            Assert.That(diagnostic.QualifiedDownloadHost, Is.EqualTo(qualified));
            Assert.That(diagnostic.NonemptyTempauth, Is.EqualTo(tempauth));
            Assert.That(diagnostic.CapturesSeeded && diagnostic.CaptureRowPresent, Is.True);
            Assert.That(diagnostic.Attempts, Is.Zero);
            Assert.That(diagnostic.FetchClass, Is.EqualTo(qualified && tempauth == true ? "personal" : null));
            Assert.That(serialized, Does.Contain("captureDiagnostics"));
            Assert.That(serialized, Does.Not.Contain("private-capability-marker").And.Not.Contain("tenant.sharepoint.com").And.Not.Contain("evil.example"));
            Assert.That(source.Requests, Is.Empty);
        });
        Assert.That(Json.WriteString(await Row(fixture)), Is.EqualTo(before));
        Assert.That(await database.Entities.Load<TeamsAttachmentChunk>(DB.Count()).ExecuteScalarAsync<long>(), Is.Zero);
        if (qualified && tempauth == false) {
            Assert.That(item.Availability, Is.EqualTo("unavailable"));
            Assert.That(item.Reason, Is.EqualTo("auth-unavailable"));
            Assert.That(item.SourceStatus, Is.Null);
            using HttpResponseMessage content = await Content(fixture, id);
            Assert.That(content.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(await content.Content.ReadAsStringAsync(), Does.Contain("captureDiagnostics"));
        }
    }

    /// <summary>Native descriptor positions retain missing-child and stored-claim distinctions.</summary>
    /// <param name="seeded">The retained parent marker.</param>
    /// <returns>The asynchronous qualification.</returns>
    [TestCase(false), TestCase(true), Parallelizable]
    public async Task CaptureDiagnosticsKeepsCardinalityAndMissingChildSemantics(bool seeded) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = Fixture(database);
        long id = await Post(fixture, new Dictionary<string, object> { ["contentType"] = "text/html", ["content"] = "safe" },
            Document(), Embedded([1]), new Dictionary<string, object> { ["contentType"] = "image/png", ["contentUrl"] = TeamsWebhookFixture.ServiceUrl + "v3/attachments/image1/views/original" });
        await database.Entities.Delete<TeamsAttachmentCapture>().Where(row => row.NativeIndex == 1).ExecuteAsync();
        await database.Entities.Update<TeamsActivityObservation>().Set(row => row.AttachmentCapturesSeeded == seeded).ExecuteAsync();
        await database.Entities.Update<TeamsAttachmentCapture>().Set(row => row.FetchClass == "private-unexpected-class-marker").Where(row => row.NativeIndex == 0).ExecuteAsync();
        await database.Entities.Update<TeamsAttachmentCapture>().Set(row => row.State == "unavailable", row => row.Reason == "auth-unavailable", row => row.Attempts == 1).Where(row => row.NativeIndex == 3).ExecuteAsync();
        ITeamsActivityService messages = fixture.Host.Services.GetRequiredService<ITeamsActivityService>();
        TeamsActivityDetails activity = await messages.GetActivityAsync(database.RecipientId, id);
        Assert.That(activity.Attachments.Select(item => item.Index), Is.EqualTo(new[] { 0, 1, 2, 3 }));
        Assert.That(activity.Attachments.All(item => item.CaptureDiagnostics.CapturesSeeded == seeded), Is.True);
        TeamsAttachmentCaptureDiagnostics missing = activity.Attachments[1].CaptureDiagnostics;
        Assert.Multiple(() => {
            Assert.That(missing.CaptureRowPresent, Is.False);
            Assert.That(missing.FetchClass, Is.Null);
            Assert.That(missing.Attempts, Is.Null);
            Assert.That(activity.Attachments[0].CaptureDiagnostics.FetchClass, Is.EqualTo("unknown"));
            Assert.That(activity.Attachments[0].CaptureDiagnostics.DownloadUrlPresent, Is.False);
            Assert.That(activity.Attachments[0].CaptureDiagnostics.QualifiedDownloadHost, Is.Null);
            Assert.That(activity.Attachments[0].CaptureDiagnostics.NonemptyTempauth, Is.Null);
            Assert.That(activity.Attachments[2].CaptureDiagnostics.FetchClass, Is.EqualTo("embedded"));
            Assert.That(activity.Attachments[3].CaptureDiagnostics.FetchClass, Is.EqualTo("inline"));
            Assert.That(activity.Attachments[3].CaptureDiagnostics.Attempts, Is.EqualTo(1));
            Assert.That(activity.Attachments[3].Reason, Is.EqualTo("auth-unavailable"));
            Assert.That(Json.WriteString(activity.Attachments), Does.Not.Contain("private-unexpected-class-marker"));
        });
        Assert.That(Json.WriteString(await messages.GetAttachmentAsync(database.RecipientId, id, 3)), Is.EqualTo(Json.WriteString(activity.Attachments[3])));
    }

    /// <summary>Diagnostic reads preserve the original recipient and current authority gates.</summary>
    /// <param name="changed">The revoked authority.</param>
    /// <returns>The asynchronous qualification.</returns>
    [TestCase("outsider"), TestCase("admin"), TestCase("expired"), TestCase("disabled"), TestCase("bot"), TestCase("tenant"), TestCase("origin")]
    [Parallelizable]
    public async Task CaptureDiagnosticsPreservesAuthority(string changed) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = Fixture(database);
        long id = await Post(fixture, Document());
        ITeamsActivityService messages = fixture.Host.Services.GetRequiredService<ITeamsActivityService>();
        Assert.That((await messages.GetAttachmentAsync(database.RecipientId, id, 0)).CaptureDiagnostics, Is.Not.Null);
        long caller = database.RecipientId;
        if (changed is "outsider" or "admin") {
            caller = database.OtherId;
            if (changed == "outsider") caller = await database.AddUserAsync(true, ["read"]);
        }
        if (changed == "expired") await database.Entities.Update<TeamsActivityObservation>().Set(row => row.ExpiresAt == 1L).ExecuteAsync();
        if (changed == "disabled") await database.Entities.Update<Backend.Models.Users.User>().Set(user => user.Enabled == false).Where(user => user.Id == caller).ExecuteAsync();
        if (changed == "bot") await database.Entities.Update<TeamsActivityObservation>().Set(row => row.BotAppId == "other").ExecuteAsync();
        if (changed == "tenant") await database.Entities.Update<TeamsActivityObservation>().Set(row => row.TenantId == "invalid").ExecuteAsync();
        if (changed == "origin") await database.Entities.Update<TeamsMessageOrigin>().Set(row => row.BotAppId == "other").ExecuteAsync();
        using HttpResponseMessage response = await fixture.Host.Send(HttpMethod.Get, $"api/messages/{id}/teams/attachments/0", fixture.UserToken(caller));
        Assert.That(response.StatusCode, Is.AnyOf(HttpStatusCode.NotFound, HttpStatusCode.Forbidden));
        Assert.That(await response.Content.ReadAsStringAsync(), Does.Not.Contain("captureDiagnostics"));
    }

    /// <summary>Nonpersonal native file descriptors report absent URL flags and preserve native positions.</summary>
    /// <returns>The asynchronous qualification.</returns>
    [Test, Parallelizable]
    public async Task CaptureDiagnosticsReportsNonpersonalAbsentUrl() {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = Fixture(database);
        long id = await Post(fixture, new Dictionary<string, object> { ["contentType"] = "application/vnd.microsoft.teams.file.download.info" });
        TeamsActivityObservation parent = await database.Entities.Load<TeamsActivityObservation>().ExecuteEntityAsync();
        Dictionary<string, object> raw = Json.Read<Dictionary<string, object>>(Encoding.UTF8.GetString(parent.RawActivity));
        ((Dictionary<string, object>)raw["conversation"])["conversationType"] = "groupChat";
        await database.Entities.Update<TeamsActivityObservation>().Set(row => row.RawActivity == Encoding.UTF8.GetBytes(Json.WriteString(raw))).ExecuteAsync();
        ITeamsActivityService messages = fixture.Host.Services.GetRequiredService<ITeamsActivityService>();
        TeamsAttachmentCaptureDiagnostics diagnostic = (await messages.GetAttachmentAsync(database.RecipientId, id, 0)).CaptureDiagnostics;
        Assert.Multiple(() => {
            Assert.That(diagnostic.DownloadInfoDescriptor, Is.True);
            Assert.That(diagnostic.PersonalConversation, Is.False);
            Assert.That(diagnostic.DownloadUrlPresent, Is.False);
            Assert.That(diagnostic.QualifiedDownloadHost, Is.Null);
            Assert.That(diagnostic.NonemptyTempauth, Is.Null);
        });
        using HttpResponseMessage response = await Content(fixture, id, index: 1);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }
    /// <summary>Rejected personal responses emit only bounded facts through the registered HTTP path.</summary>
    [TestCase(401, true, false, false, "tenant.sharepoint.com", false, "malformed-audience"), TestCase(401, true, false, false, "tenant.sharepoint.com", false, "malformed-name"), TestCase(401, true, false, false, "tenant.sharepoint.com", false, "malformed-roles")]
    [TestCase(401, true, false, false, "tenant.sharepoint.com", false, "readable", true)]
    [TestCase(401, true, false, false, "tenant.sharepoint.com", true), TestCase(401, true, false, false, "tenant.sharepoint.com", false, "opaque"), TestCase(401, true, false, false, "tenant.sharepoint.com", false, "oversized")]
    [TestCase(401, true, true, false), TestCase(403, true, false, false), TestCase(401, true, false, true), TestCase(401, false, false, false), TestCase(200, true, false, false), TestCase(401, true, false, true, "other.sharepoint.com")]
    public async Task PersonalFailureEventUsesActualRequest(int status, bool federated, bool descriptorTenant, bool redirect, string redirectHost = "tenant.sharepoint.com", bool realmOnly = false, string tokenKind = "readable", bool federationFailure = false) {
        string path = Path.GetTempFileName();
        bool bearerExpected = federated && !federationFailure;
        const string marker = "private-diagnostic-leak-marker";
        try {
            await File.WriteAllTextAsync(path, marker);
            using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
            using TeamsAttachmentSourceHandler oauth = new();
            using TeamsAttachmentSourceHandler file = new();
            using LogCapture logs = new();
            string token = Convert.ToBase64String(Encoding.UTF8.GetBytes("{\"alg\":\"RS256\",\"private\":\"private-header-marker\"}")).TrimEnd('=').Replace('+', '-').Replace('/', '_') + "." + Convert.ToBase64String(Encoding.UTF8.GetBytes(Json.WriteString(new Dictionary<string, object> { ["aud"] = "00000003-0000-0ff1-ce00-000000000000", ["tid"] = TeamsWebhookFixture.TenantId, ["appid"] = TeamsWebhookFixture.ClientId, ["roles"] = new[] { marker }, ["private"] = marker }))).TrimEnd('=').Replace('+', '-').Replace('/', '_') + "." + Convert.ToBase64String(Encoding.UTF8.GetBytes("private-signature-marker")).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            if (tokenKind != "readable") token = tokenKind == "opaque" ? "private-opaque-marker" : new string('x', 65537);
            string? malformed = tokenKind switch {
                "malformed-audience" => "{\"aud\":\"\\uD800\"}",
                "malformed-name" => "{\"\\uD800\":1}",
                "malformed-roles" => "{\"roles\":[\"\\uD800\"]}", _ => null
            };
            if (malformed != null) token = "a." + Convert.ToBase64String(Encoding.UTF8.GetBytes(malformed)).TrimEnd('=').Replace('+', '-').Replace('/', '_') + ".c";
            oauth.Respond = (request, _) => Task.FromResult(request.Method == HttpMethod.Post ? new HttpResponseMessage(federationFailure ? HttpStatusCode.BadRequest : HttpStatusCode.OK) { Content = new StringContent(Json.WriteString(new Dictionary<string, object> { ["access_token"] = token, ["token_type"] = "Bearer", ["expires_in"] = 3600 }), Encoding.UTF8, "application/json") } : FileOAuthResponse(request));
            string guid = "11111111-2222-3333-4444-555555555555";
            file.Respond = (request, _) => {
                Assert.That(request.Headers.Authorization?.Scheme == "Bearer", Is.EqualTo(bearerExpected));
                Assert.That(request.Headers.Authorization?.Parameter, Is.EqualTo(bearerExpected ? token : null));
                HttpResponseMessage response = new((HttpStatusCode)status) { Content = new StreamContent(new TeamsUnreadableBodyStream()) };
                if (status == 200) response.Content = new ByteArrayContent([1, 2, 3]);
                response.Headers.TryAddWithoutValidation("WWW-Authenticate", "Bearer error=\"" + (status == 403 ? "insufficient_scope" : "invalid_token") + "\", realm=\"" + marker + "\", claims=\"" + marker + "\", error_description=\"" + marker + "\"");
                if (realmOnly) { response.Headers.Remove("WWW-Authenticate"); response.Headers.TryAddWithoutValidation("WWW-Authenticate", "Bearer realm=\"" + marker + "\""); }
                response.Headers.TryAddWithoutValidation("SPRequestGuid", guid);
                response.Headers.TryAddWithoutValidation("request-id", guid.Replace("-", ""));
                response.Headers.TryAddWithoutValidation("x-ms-request-id", marker);
                response.Headers.TryAddWithoutValidation("X-Private", marker);
                if (redirect && file.Requests.Count == 1) {
                    response.StatusCode = HttpStatusCode.Found;
                    response.Headers.Location = new Uri("https://" + redirectHost + "/" + marker);
                }
                return Task.FromResult(response);
            };
            using TeamsRoutingFixture fixture = new(database, overrides: federated ? new Dictionary<string, string?> { ["AZURE_FEDERATED_TOKEN_FILE"] = path } : null, configureServices: services => {
                services.AddLogging(builder => builder.AddProvider(logs));
                services.Configure<HttpClientFactoryOptions>("TeamsFileTokens", options => options.HttpMessageHandlerBuilderActions.Add(builder => builder.PrimaryHandler = oauth));
                services.Configure<HttpClientFactoryOptions>("TeamsAttachmentFile", options => options.HttpMessageHandlerBuilderActions.Add(builder => builder.PrimaryHandler = file));
            });
            Dictionary<string, object> descriptor = (Dictionary<string, object>)Document("https://tenant.sharepoint.com/" + marker + (bearerExpected ? "" : "?tempauth=" + marker));
            if (descriptorTenant) ((Dictionary<string, object>)descriptor["content"])["tenantId"] = TeamsWebhookFixture.TenantId;
            long id = await Post(fixture, descriptor);
            await Service(fixture).CaptureNextAsync(default);
            TeamsAttachmentCapture row = await Row(fixture);
            bool refused = redirectHost != "tenant.sharepoint.com";
            var events = logs.Entries.Where(entry => entry.Fields.GetValueOrDefault("{OriginalFormat}")?.ToString()?.StartsWith("TeamsPersonalFileSourceDenied ") == true).ToArray();
            Assert.That(file.Requests.Count, Is.EqualTo(redirect && !refused ? 2 : 1));
            Assert.Multiple(() => {
                Assert.That(events.Length, Is.EqualTo(status == 200 || refused ? 0 : 1));
                if (status != 200 && !refused) Assert.That(row.Reason, Is.EqualTo("source-denied"));
            });
            Assert.That(row.Attempts, Is.EqualTo(1));
            if (events.Length == 1) {
                var entry = events.Single();
                Assert.Multiple(() => {
                    Assert.That(entry.Level, Is.EqualTo(LogLevel.Warning));
                    Assert.That(entry.Exception, Is.Null);
                    Assert.That(entry.Fields["MessageId"], Is.EqualTo(id));
                    Assert.That(entry.Fields["NativeIndex"], Is.EqualTo(0));
                    Assert.That(entry.Fields["AttemptId"], Is.EqualTo(row.AttemptId));
                    Assert.That(entry.Fields["AttemptNumber"], Is.EqualTo(1));
                    Assert.That(entry.Fields["Status"], Is.EqualTo(status));
                    Assert.That(entry.Fields["BearerPresent"], Is.EqualTo(bearerExpected));
                    Assert.That(entry.Fields["TenantSource"], Is.EqualTo(!federated ? "none" : descriptorTenant ? "descriptor" : "channel"));
                    Assert.That(entry.Fields["RedirectHop"], Is.EqualTo(redirect ? 1 : 0));
                    Assert.That(entry.Fields["Challenge"], Is.EqualTo(realmOnly ? "bearer-other" : status == 403 ? "insufficient-scope" : "invalid-token"));
                    Assert.That(entry.Fields["SpRequestGuid"], Is.EqualTo(guid));
                    Assert.That(entry.Fields["RequestId"], Is.EqualTo(guid));
                    Assert.That(entry.Fields["XMsRequestId"], Is.Null);
                    Assert.That(entry.Fields["TokenProfile"], Is.EqualTo(bearerExpected ? tokenKind == "readable" ? "readable" : "unreadable" : "absent"));
                    Assert.That(entry.Fields["AudienceKind"], Is.EqualTo(bearerExpected && tokenKind == "readable" ? "sharepoint-app-id" : "unknown"));
                    Assert.That(entry.Fields["AudienceResourceMatches"], Is.EqualTo(bearerExpected && tokenKind == "readable" ? true : (bool?)null));
                    Assert.That(entry.Fields["AudienceHostMatches"], Is.Null);
                    Assert.That(entry.Fields["TokenTenantMatchesSelected"], Is.EqualTo(bearerExpected && tokenKind == "readable" ? true : (bool?)null));
                    Assert.That(entry.Fields["TokenClientMatchesBot"], Is.EqualTo(bearerExpected && tokenKind == "readable" ? true : (bool?)null));
                    Assert.That(entry.Fields["RolesPresent"], Is.EqualTo(bearerExpected && tokenKind == "readable" ? true : (bool?)null));
                    Assert.That(row.State, Is.EqualTo("unavailable"));
                    Assert.That(row.Reason, Is.EqualTo("source-denied"));
                    Assert.That(row.SourceStatus, Is.EqualTo(status));
                });
            }
            ITeamsActivityService messages = fixture.Host.Services.GetRequiredService<ITeamsActivityService>();
            Assert.That(oauth.Requests.Count(request => request.Uri.Contains("/oauth2/v2.0/token")), Is.EqualTo(federated ? 1 : 0));
            string details = Json.WriteString(await messages.GetActivityAsync(database.RecipientId, id));
            Assert.That(string.Join("\n", logs.Messages), Does.Not.Contain(marker).And.Not.Contain("private-file-bearer").And.Not.Contain(token).And.Not.Contain("private-header-marker").And.Not.Contain("private-signature-marker"));
            foreach (var entry in logs.Entries) {
                Assert.That(Json.WriteString(entry.Fields), Does.Not.Contain(marker).And.Not.Contain("private-file-bearer").And.Not.Contain(token).And.Not.Contain("private-header-marker").And.Not.Contain("private-signature-marker"));
                Assert.That(entry.Exception?.ToString() ?? "", Does.Not.Contain(marker));
            }
            Assert.That(details, Does.Not.Contain(marker).And.Not.Contain("private-file-bearer").And.Not.Contain(token).And.Not.Contain("private-header-marker").And.Not.Contain("private-signature-marker"));
        } finally { File.Delete(path); }
    }

    /// <summary>Inline rejection and embedded bytes never emit the personal-source event.</summary>
    [TestCase(true), TestCase(false)]
    public async Task NonpersonalCaptureHasNoPersonalFailureEvent(bool inline) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsAttachmentSourceHandler source = new();
        using LogCapture logs = new();
        source.Respond = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StreamContent(new TeamsUnreadableBodyStream()) });
        using TeamsRoutingFixture fixture = Fixture(database, source, configure: services => services.AddLogging(builder => builder.AddProvider(logs)));
        await Post(fixture, inline ? new Dictionary<string, object> { ["contentType"] = "image/png", ["contentUrl"] = TeamsWebhookFixture.ServiceUrl + "v3/attachments/image1/views/original" } : Embedded([1, 2, 3]));
        await Service(fixture).CaptureNextAsync(default);
        Assert.That(source.Requests.Count, Is.EqualTo(inline ? 1 : 0));
        Assert.That((await Row(fixture)).State, Is.EqualTo(inline ? "unavailable" : "captured"));
        Assert.That(logs.Messages.Any(message => message.StartsWith("TeamsPersonalFileSourceDenied ")), Is.False);
    }

}
