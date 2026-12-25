using System.Net;
using System.Text;
using Backend.Models.Auth;
using Backend.Models.Messages;
using Backend.Models.Teams;
using Backend.Services.Teams;
using Backend.tests.Fixtures;
using Pooshit.Json;
using Pooshit.Ocelot.Tokens;

namespace Backend.tests.Tests;

/// <summary>Exercises the closed native approval boundary through actual Startup and controlled Connector I/O.</summary>
[TestFixture, Parallelizable]
public sealed class TeamsApprovalTests {
    static async Task<T> Read<T>(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK) {
        using (response) {
            string body = await response.Content.ReadAsStringAsync();
            Assert.That(response.StatusCode, Is.EqualTo(expected), body);
            return Json.Read<T>(body);
        }
    }

    static async Task Status(HttpResponseMessage response, HttpStatusCode expected) {
        using (response)
            Assert.That(response.StatusCode, Is.EqualTo(expected), await response.Content.ReadAsStringAsync());
    }

    static async Task<TeamsApprovalView> Register(TeamsApprovalFixture fixture, TeamsApprovalRegistration manifest) =>
        await Read<TeamsApprovalView>(await fixture.Send(HttpMethod.Post, "", fixture.Registrar, Json.WriteString(manifest)));

    static Task<HttpResponseMessage> Dispatch(TeamsApprovalFixture fixture, string id, string? body = null) =>
        fixture.Send(HttpMethod.Put, "/" + id + "/messages/card", fixture.Handler, body);

    static async Task<TeamsApprovalView> View(TeamsApprovalFixture fixture, string id) =>
        await Read<TeamsApprovalView>(await fixture.Send(HttpMethod.Get, "/" + id, fixture.Verifier));

    /// <summary>Checks a card answer whose approval id holds a NUL is refused where the database cannot compare it.</summary>
    /// <param name="postgres">Whether to run on PostgreSQL.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase(false), TestCase(true), Parallelizable]
    public async Task ReceiveAsync_NulInApprovalId_IsRefusedOnlyWhereUnstorable(bool postgres) {
        using TeamsApprovalFixture fixture = await TeamsApprovalFixture.Create(postgres);

        using HttpResponseMessage response = await fixture.Routing.Host.Post(fixture.Routing.Host.Token(),
            TeamsApprovalFixture.Activity("nul-answer", "a\0b"));

        Assert.That(response.StatusCode, Is.EqualTo(postgres ? HttpStatusCode.BadRequest : HttpStatusCode.OK),
            await response.Content.ReadAsStringAsync());
    }

    /// <summary>Checks registration echo, opaque core digests, exact final native artifact and literal review.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test]
    public async Task IntentReviewAndFinalCardAreImmutable() {
        using TeamsApprovalFixture fixture = await TeamsApprovalFixture.Create();
        TeamsApprovalRegistration r = fixture.Manifest();
        TeamsApprovalView view = await Register(fixture, r);
        Assert.That(view.Eligibility.Valid, Is.True);
        Assert.That(view.Registration.RequestHash, Is.EqualTo(r.RequestHash));
        Assert.That(view.Registration.PresentationHash, Is.EqualTo(r.PresentationHash));
        Assert.That(view.CardHash, Is.EqualTo(TeamsApprovalCodec.TextHash(view.FinalCardJson)));
        Dictionary<string, object> card = Json.Read<Dictionary<string, object>>(view.FinalCardJson);
        Assert.That(card["type"], Is.EqualTo("AdaptiveCard"));
        Assert.That(card["version"], Is.EqualTo("1.6"));
        foreach (Dictionary<string, object> block in ((object[])card["body"]).Cast<Dictionary<string, object>>()) {
            Assert.That(block.Keys, Is.EquivalentTo(new[] { "type", "inlines" }));
            Assert.That(block["type"], Is.EqualTo("RichTextBlock"));
            object[] inlines = (object[])block["inlines"];
            Assert.That(inlines, Has.Length.EqualTo(1));
            Dictionary<string, object> run = (Dictionary<string, object>)inlines.Single();
            Assert.That(run.Keys, Is.EquivalentTo(new[] { "type", "text" }));
            Assert.That(run["type"], Is.EqualTo("TextRun"));
            Assert.That(run["text"], Is.TypeOf<string>());
        }
        string literal = string.Join("\n", ((object[])card["body"]).Cast<Dictionary<string, object>>()
            .Select(block => ((Dictionary<string, object>)((object[])block["inlines"])[0])["text"]));
        foreach (string value in new[] { r.RealTarget.Url, r.RealTarget.Purpose, r.TestTarget.Url, r.TestTarget.IsolationLabel,
                     r.RecordJson, r.Test.ReceiptJson, r.CodeHash, r.ProfileHash, r.AdapterRevision, r.IntentHash,
                     r.TargetBindingHash, r.TestBindingHash, r.ExpiresAt.ToString() })
            Assert.That(literal, Does.Contain(value));
        object[] actions = (object[])card["actions"];
        Assert.That(actions, Has.Length.EqualTo(2));
        foreach ((int index, string title, string answer) in new[] { (0, "Ja, ausführen", "yes"), (1, "Nein", "no") }) {
            Dictionary<string, object> action = (Dictionary<string, object>)actions[index];
            Assert.That(action.Keys, Is.EquivalentTo(new[] { "type", "title", "data" }));
            Assert.That(action["type"], Is.EqualTo("Action.Submit"));
            Assert.That(action["title"], Is.EqualTo(title));
            Dictionary<string, object> data = (Dictionary<string, object>)action["data"];
            Assert.That(data.Keys, Is.EquivalentTo(new[] { "q", "answer" }));
            Assert.That(data["q"], Is.EqualTo(r.ApprovalId));
            Assert.That(data["answer"], Is.EqualTo(answer));
        }
        TeamsApprovalView repeated = await Register(fixture, r);
        Assert.That(repeated.RegistrationHash, Is.EqualTo(view.RegistrationHash));
        Assert.That(repeated.FinalCardJson, Is.EqualTo(view.FinalCardJson));
        await Status(await Dispatch(fixture, r.ApprovalId), HttpStatusCode.OK);
        Dictionary<string, object> wire = Json.Read<Dictionary<string, object>>(fixture.Routing.Host.Connector.Bodies.Single());
        object actualCard = ((Dictionary<string, object>)((object[])wire["attachments"])[0])["content"];
        Assert.That(Json.WriteString(actualCard), Is.EqualTo(Json.WriteString(card)));
        Assert.That(fixture.Routing.Host.Connector.Destinations.Single().ToString(), Does.Contain("conversation-1/activities"));
        Assert.That(Json.WriteString(wire), Does.Not.Contain("receiver.invalid/append\",\"method"));
        r.CodeHash = new('c', 64);
        await Status(await fixture.Send(HttpMethod.Post, "", fixture.Registrar, Json.WriteString(r)), HttpStatusCode.Conflict);
        Assert.That(await fixture.Database.Entities.Load<TeamsApprovalRequest>(DB.Count()).ExecuteScalarAsync<long>(), Is.EqualTo(1));
    }

    /// <summary>Checks actual key purpose gates precede malformed and oversized application body processing.</summary>
    /// <param name="principal">The unqualified principal.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase("handler"), TestCase("verifier"), TestCase("same-user-wrong-key"), TestCase("jwt"), TestCase("anonymous")]
    public async Task PurposePinnedKeysAreRequired(string principal) {
        using TeamsApprovalFixture fixture = await TeamsApprovalFixture.Create();
        string? token = principal switch {
            "handler" => fixture.Handler.PlaintextKey, "verifier" => fixture.Verifier.PlaintextKey,
            "same-user-wrong-key" => fixture.WrongKey.PlaintextKey,
            "jwt" => fixture.Routing.UserToken(fixture.Registrar.UserId!.Value), _ => null
        };
        foreach (string body in new[] { "{malformed", new string('x', 25 * 1024) }) {
            int reads = fixture.Probe.BodyReads;
            int stores = fixture.StoreProbe.Calls;
            await Status(await fixture.Routing.Host.Send(HttpMethod.Post, TeamsApprovalFixture.Root, token,
                new TeamsChunkedContent(body)), principal is "jwt" or "anonymous" ? HttpStatusCode.Unauthorized : HttpStatusCode.Forbidden);
            Assert.That(fixture.Probe.BodyReads, Is.EqualTo(reads));
            Assert.That(fixture.StoreProbe.Calls, Is.EqualTo(stores));
            await Status(await fixture.Routing.Host.Send(HttpMethod.Put, TeamsApprovalFixture.Root + "/" + fixture.Manifest().ApprovalId + "/messages/card",
                token, new StringContent(body)), principal == "handler" ? (body.Length > 24 * 1024 ? HttpStatusCode.RequestEntityTooLarge : HttpStatusCode.BadRequest) :
                principal is "jwt" or "anonymous" ? HttpStatusCode.Unauthorized : HttpStatusCode.Forbidden);
            if (principal != "handler") {
                Assert.That(fixture.Probe.BodyReads, Is.EqualTo(reads));
                Assert.That(fixture.StoreProbe.Calls, Is.EqualTo(stores));
            }
        }
        Assert.That(await fixture.Database.Entities.Load<TeamsApprovalRequest>(DB.Count()).ExecuteScalarAsync<long>(), Is.Zero);
        Assert.That(await fixture.Database.Entities.Load<TeamsSend>(DB.Count()).ExecuteScalarAsync<long>(), Is.Zero);
        Assert.That(fixture.Routing.Host.Connector.Methods, Is.Empty);
        await Status(await fixture.Send(HttpMethod.Post, "", fixture.Registrar, "{malformed"), HttpStatusCode.BadRequest);
        Assert.That(fixture.Probe.BodyReads, Is.GreaterThan(0));
    }

    /// <summary>Checks every private route requires its exact purpose and exposes no ordinary native facts.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test]
    public async Task ProtectedReadsAreRealmAndPurposeScoped() {
        using TeamsApprovalFixture fixture = await TeamsApprovalFixture.Create();
        TeamsApprovalRegistration r = fixture.Manifest();
        await Register(fixture, r);
        foreach (ApiKeyDetails key in new[] { fixture.Handler, fixture.WrongKey }) {
            await Status(await fixture.Send(HttpMethod.Get, "/" + r.ApprovalId, key), HttpStatusCode.Forbidden);
            await Status(await fixture.Send(HttpMethod.Get, "/" + r.ApprovalId + "/decisions/fake", key), HttpStatusCode.Forbidden);
        }
        await Status(await fixture.Send(HttpMethod.Get, "/" + r.ApprovalId + "/decisions/fake", fixture.Registrar), HttpStatusCode.Forbidden);
        foreach (ApiKeyDetails key in new[] { fixture.Registrar, fixture.Verifier })
            await Status(await fixture.Send(HttpMethod.Put, "/" + r.ApprovalId + "/messages/card", key, "{"), HttpStatusCode.Forbidden);
        string safe = await (await fixture.Send(HttpMethod.Get, "/" + r.ApprovalId + "/messages/card", fixture.Handler)).Content.ReadAsStringAsync();
        Assert.That(Json.Read<Dictionary<string, object>>(safe).Keys, Is.EquivalentTo(new[] { "approvalId", "state" }));
        r.ApprovalId = Guid.NewGuid().ToString("D");
        r.RealmId = "other-realm";
        await Status(await fixture.Send(HttpMethod.Post, "", fixture.Registrar, Json.WriteString(r)), HttpStatusCode.Forbidden);
        await Status(await fixture.Send(HttpMethod.Get, "/" + r.ApprovalId, fixture.Verifier), HttpStatusCode.NotFound);
    }

    /// <summary>Rejects malformed closed protocol material before store or Connector mutation.</summary>
    /// <param name="scenario">The invalid grammar, shape, type or bound.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase("truncated"), TestCase("trailing"), TestCase("duplicate"), TestCase("escaped-duplicate"), TestCase("nested-duplicate"),
     TestCase("unknown"), TestCase("null"), TestCase("array"), TestCase("numeric-string"), TestCase("float"), TestCase("exponent"),
     TestCase("overflow"), TestCase("narrowing"), TestCase("nonfinite"), TestCase("negative"), TestCase("surrogate"), TestCase("comment"), TestCase("comma"),
     TestCase("field-bound"), TestCase("hash"), TestCase("uuid"), TestCase("url"), TestCase("record-unknown"),
     TestCase("record-duplicate"), TestCase("receipt"), TestCase("future-test"), TestCase("stale-test"), TestCase("expired")]
    public async Task ClosedProtocolRejectsMalformedMaterial(string scenario) {
        using TeamsApprovalFixture fixture = await TeamsApprovalFixture.Create();
        TeamsApprovalRegistration r = fixture.Manifest();
        if (scenario == "field-bound") r.TaskId = new string('ü', 65);
        if (scenario == "hash") r.IntentHash = new('A', 64);
        if (scenario == "uuid") r.EffectId = Guid.NewGuid().ToString("N");
        if (scenario == "url") r.RealTarget.Url += "?token=forbidden";
        if (scenario == "future-test") r.Test.CompletedAt += 1;
        if (scenario == "stale-test") r.Test.CompletedAt -= 301;
        if (scenario == "expired") r.ExpiresAt = fixture.Clock.Now.ToUnixTimeSeconds();
        if (scenario == "record-unknown") r.RecordJson = "{\"kind\":\"controlled-effect-check\",\"text\":\"ok\",\"x\":1}";
        if (scenario == "record-duplicate") r.RecordJson = "{\"kind\":\"controlled-effect-check\",\"text\":\"ok\",\"text\":\"bad\"}";
        if (scenario.StartsWith("record-")) r.RecordHash = TeamsApprovalCodec.TextHash(r.RecordJson);
        if (scenario == "receipt") { r.Test.ReceiptJson = "{}"; r.Test.ReceiptHash = TeamsApprovalCodec.TextHash("{}"); }
        string body = Json.WriteString(r);
        body = scenario switch {
            "truncated" => body[..^1], "trailing" => body + "{}", "duplicate" => body.Insert(1, "\"version\":1,"),
            "escaped-duplicate" => body.Insert(1, "\"vers\\u0069on\":1,"), "nested-duplicate" => body.Replace("\"method\":\"POST\"", "\"method\":\"POST\",\"method\":\"POST\""),
            "unknown" => body.Insert(1, "\"extra\":true,"), "null" => body.Replace("\"version\":1", "\"version\":null"),
            "array" => body.Replace("\"version\":1", "\"version\":[]"), "numeric-string" => body.Replace("\"version\":1", "\"version\":\"1\""),
            "float" => body.Replace("\"version\":1", "\"version\":1.0"), "exponent" => body.Replace("\"version\":1", "\"version\":1e0"),
            "narrowing" => body.Replace("\"version\":1", "\"version\":4294967297"),
            "overflow" => body.Replace("\"version\":1", "\"version\":9223372036854775808"), "negative" => body.Replace("\"version\":1", "\"version\":-1"),
            "nonfinite" => body.Replace("\"version\":1", "\"version\":1e9999"), "surrogate" => body.Replace("task-1", "\\uD800"),
            "comment" => body.Insert(1, "/*x*/"), "comma" => body[..^1] + ",}", _ => body
        };
        await Status(await fixture.Send(HttpMethod.Post, "", fixture.Registrar, body), HttpStatusCode.BadRequest);
        Assert.That(await fixture.Database.Entities.Load<TeamsApprovalRequest>(DB.Count()).ExecuteScalarAsync<long>(), Is.Zero);
        Assert.That(fixture.Routing.Host.Connector.Methods, Is.Empty);
    }

    /// <summary>Checks known and streaming body bounds and invalid UTF8 fail safely.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test]
    public async Task BodyBoundsAndUtf8AreEnforced() {
        using TeamsApprovalFixture fixture = await TeamsApprovalFixture.Create();
        await Status(await fixture.Send(HttpMethod.Post, "", fixture.Registrar, new string('x', 24 * 1024 + 1)), HttpStatusCode.RequestEntityTooLarge);
        await Status(await fixture.Routing.Host.PostBody(fixture.Registrar.PlaintextKey, new TeamsChunkedContent(new string('x', 24 * 1024 + 1)),
            TeamsApprovalFixture.Root), HttpStatusCode.RequestEntityTooLarge);
        await Status(await fixture.Routing.Host.PostBody(fixture.Registrar.PlaintextKey, new ByteArrayContent([0xff, 0xfe]),
            TeamsApprovalFixture.Root), HttpStatusCode.BadRequest);
        Assert.That(await fixture.Database.Entities.Load<TeamsApprovalRequest>(DB.Count()).ExecuteScalarAsync<long>(), Is.Zero);
    }

    /// <summary>Checks exact-byte nested JSON and Unicode boundary values remain unnormalized.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test]
    public async Task PooshitWriterAndEmptyRecordTextRemainCompatible() {
        using TeamsApprovalFixture fixture = await TeamsApprovalFixture.Create();
        TeamsApprovalRegistration r = fixture.Manifest();
        r.TaskId = new string('ü', 64);
        r.RecordJson = "{ \"text\":\"\", \"kind\":\"controlled-effect-check\" }";
        r.RecordHash = TeamsApprovalCodec.TextHash(r.RecordJson);
        r.Test.ReceiptJson = Json.WriteString(new Dictionary<string, object> { ["operationKey"] = r.Test.OperationKey,
            ["recordHash"] = r.RecordHash, ["receiptId"] = "receipt-ü", ["status"] = "appended" });
        r.Test.ReceiptHash = TeamsApprovalCodec.TextHash(r.Test.ReceiptJson);
        TeamsApprovalView view = await Register(fixture, r);
        Assert.That(view.Registration.RecordJson, Is.EqualTo(r.RecordJson));
        Assert.That(view.Registration.Test.ReceiptJson, Is.EqualTo(r.Test.ReceiptJson));
        Assert.That(view.RegistrationHash, Is.EqualTo(TeamsApprovalCodec.RegistrationHash(r)));
    }

    /// <summary>Checks dispatch is an empty reference request and concurrent/repeated calls attempt once.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test]
    public async Task HandlerCannotSubstituteOrResend() {
        using TeamsApprovalFixture fixture = await TeamsApprovalFixture.Create();
        TeamsApprovalRegistration r = fixture.Manifest();
        await Register(fixture, r);
        foreach (string body in new[] { "{}", " ", "{\"target\":\"other\"}", "{\"card\":{}}" })
            await Status(await Dispatch(fixture, r.ApprovalId, body), HttpStatusCode.BadRequest);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Routing.Host.Connector.ResponseBarrier = release.Task;
        Task<HttpResponseMessage> first = Dispatch(fixture, r.ApprovalId);
        await fixture.Routing.Host.Connector.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Status(await Dispatch(fixture, r.ApprovalId), HttpStatusCode.Conflict);
        release.SetResult();
        await Status(await first, HttpStatusCode.OK);
        await Status(await Dispatch(fixture, r.ApprovalId), HttpStatusCode.OK);
        Assert.That(fixture.Routing.Host.Connector.Methods, Has.Count.EqualTo(1));
        Assert.That(await fixture.Database.Entities.Load<TeamsSend>(DB.Count()).ExecuteScalarAsync<long>(), Is.EqualTo(1));
    }

    /// <summary>Checks uncertain and definitive failure outcomes cannot send again or decide.</summary>
    /// <param name="definitive">Whether the Connector explicitly rejects the request.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase(false), TestCase(true)]
    public async Task FailedAndUnknownNeverRetryOrApprove(bool definitive) {
        using TeamsApprovalFixture fixture = await TeamsApprovalFixture.Create();
        TeamsApprovalRegistration r = fixture.Manifest();
        await Register(fixture, r);
        fixture.Routing.Host.Connector.Failure = definitive ? new HttpRequestException("synthetic rejection", null, HttpStatusCode.Forbidden) : new IOException("synthetic uncertainty");
        await Status(await Dispatch(fixture, r.ApprovalId), HttpStatusCode.BadGateway);
        await Status(await Dispatch(fixture, r.ApprovalId), HttpStatusCode.Conflict);
        await Status(await fixture.Routing.Host.Post(fixture.Routing.Host.Token(), TeamsApprovalFixture.Activity("click", r.ApprovalId)), HttpStatusCode.OK);
        Assert.That((await View(fixture, r.ApprovalId)).Decision, Is.Null);
        Assert.That(fixture.Routing.Host.Connector.Methods, Has.Count.EqualTo(1));
    }

    /// <summary>Checks native personal identity, subject and sent card matching are mandatory.</summary>
    /// <param name="scenario">The native mismatch.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase("from"), TestCase("aad"), TestCase("missing-aad"), TestCase("bot"), TestCase("tenant"), TestCase("group"),
     TestCase("conversation"), TestCase("card"), TestCase("missing-card"), TestCase("answer"), TestCase("extra"), TestCase("text"), TestCase("route")]
    public async Task OnlyBoundPersonalToniSubmitDecides(string scenario) {
        using TeamsApprovalFixture fixture = await TeamsApprovalFixture.Create();
        TeamsApprovalRegistration r = fixture.Manifest();
        await Register(fixture, r);
        await Status(await Dispatch(fixture, r.ApprovalId), HttpStatusCode.OK);
        Dictionary<string, object?> activity = TeamsApprovalFixture.Activity("click", r.ApprovalId);
        Dictionary<string, object> from = (Dictionary<string, object>)activity["from"]!;
        Dictionary<string, object> conversation = (Dictionary<string, object>)activity["conversation"]!;
        Dictionary<string, object> data = (Dictionary<string, object>)activity["value"]!;
        if (scenario == "from") from["id"] = "wrong";
        if (scenario == "aad") from["aadObjectId"] = "wrong";
        if (scenario == "missing-aad") from.Remove("aadObjectId");
        if (scenario == "bot") ((Dictionary<string, object>)activity["recipient"]!)["id"] = "wrong";
        if (scenario == "tenant") ((Dictionary<string, object>)((Dictionary<string, object>)activity["channelData"]!)["tenant"])["id"] = Guid.NewGuid().ToString();
        if (scenario == "group") conversation["conversationType"] = "groupChat";
        if (scenario == "conversation") conversation["id"] = "wrong";
        if (scenario == "card") activity["replyToId"] = "wrong";
        if (scenario == "missing-card") activity.Remove("replyToId");
        if (scenario == "answer") data["answer"] = "approve";
        if (scenario == "extra") data["decisionRef"] = "forged";
        if (scenario == "text") { activity.Remove("value"); activity["text"] = "yes approved"; }
        if (scenario == "route") activity["serviceUrl"] = "https://smba.trafficmanager.net/other/";
        using HttpResponseMessage response = await fixture.Routing.Host.Post(fixture.Routing.Host.Token(), activity);
        Assert.That((int)response.StatusCode, Is.LessThan(500), await response.Content.ReadAsStringAsync());
        Assert.That((await View(fixture, r.ApprovalId)).Decision, Is.Null);
    }

    /// <summary>Checks concurrent yes/no has one stable first decision and protected proof survives consumption/restart.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test]
    public async Task FirstCommittedDecisionWinsAndProofSurvivesConsumption() {
        using TeamsApprovalFixture fixture = await TeamsApprovalFixture.Create();
        TeamsApprovalRegistration r = fixture.Manifest();
        TeamsApprovalView registered = await Register(fixture, r);
        await Status(await Dispatch(fixture, r.ApprovalId), HttpStatusCode.OK);
        HttpResponseMessage[] results = await Task.WhenAll(
            fixture.Routing.Host.Post(fixture.Routing.Host.Token(), TeamsApprovalFixture.Activity("yes-click", r.ApprovalId)),
            fixture.Routing.Host.Post(fixture.Routing.Host.Token(), TeamsApprovalFixture.Activity("no-click", r.ApprovalId, "no")));
        foreach (HttpResponseMessage response in results) await Status(response, HttpStatusCode.OK);
        TeamsApprovalView view = await View(fixture, r.ApprovalId);
        Assert.That(view.Decision, Is.Not.Null);
        string id = view.Decision.DecisionRef;
        string answer = view.Decision.Answer;
        await Status(await fixture.Routing.Host.Post(fixture.Routing.Host.Token(), TeamsApprovalFixture.Activity("late-click", r.ApprovalId, answer == "yes" ? "no" : "yes")), HttpStatusCode.OK);
        await Status(await fixture.Routing.Host.Post(fixture.Routing.Host.Token(), TeamsApprovalFixture.Activity(view.Decision.Native.ClickActivityId, r.ApprovalId, answer)), HttpStatusCode.OK);
        Assert.That((await View(fixture, r.ApprovalId)).Decision.DecisionRef, Is.EqualTo(id));
        List<long> messages = new();
        await foreach (Message message in fixture.Database.Entities.Load<Message>().ExecuteEntitiesAsync()) messages.Add(message.Id);
        foreach (long message in messages)
            await Status(await fixture.Routing.Host.Send(HttpMethod.Delete, "api/messages/" + message, fixture.Routing.UserToken(fixture.Database.RecipientId)), HttpStatusCode.OK);
        fixture.Restart();
        TeamsApprovalProof proof = await Read<TeamsApprovalProof>(await fixture.Send(HttpMethod.Get, "/" + r.ApprovalId + "/decisions/" + id, fixture.Verifier));
        Assert.That(proof.Decision.DecisionRef, Is.EqualTo(id));
        Assert.That(proof.Decision.Answer, Is.EqualTo(answer));
        Assert.That(proof.RegistrationHash, Is.EqualTo(registered.RegistrationHash));
        Assert.That(proof.Eligibility.Valid, Is.True);
        Assert.That(Json.WriteString(proof), Does.Not.Contain("serviceUrl").And.Not.Contain("apiKey").And.Not.Contain("Plaintext"));
        await Status(await fixture.Send(HttpMethod.Get, "/" + r.ApprovalId + "/decisions/" + Guid.NewGuid(), fixture.Verifier), HttpStatusCode.NotFound);
        fixture.Clock.Now = DateTimeOffset.FromUnixTimeSeconds(r.ExpiresAt);
        TeamsApprovalProof expired = await Read<TeamsApprovalProof>(await fixture.Send(HttpMethod.Get, "/" + r.ApprovalId + "/decisions/" + id, fixture.Verifier));
        Assert.That(expired.Eligibility.Valid, Is.False);
        Assert.That(expired.Decision.DecisionRef, Is.EqualTo(id));
        fixture.Clock.Now += TimeSpan.FromDays(30);
        await Status(await fixture.Send(HttpMethod.Get, "/" + r.ApprovalId, fixture.Verifier), HttpStatusCode.NotFound);
    }

    /// <summary>Checks a pre-Sent activity is never retroactively qualified, while a fresh Sent click can decide.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test]
    public async Task PreSentClicksCannotBecomeDecisions() {
        using TeamsApprovalFixture fixture = await TeamsApprovalFixture.Create();
        TeamsApprovalRegistration r = fixture.Manifest();
        await Register(fixture, r);
        Dictionary<string, object?> early = TeamsApprovalFixture.Activity("early", r.ApprovalId);
        await Status(await fixture.Routing.Host.Post(fixture.Routing.Host.Token(), early), HttpStatusCode.OK);
        await Status(await Dispatch(fixture, r.ApprovalId), HttpStatusCode.OK);
        await Status(await fixture.Routing.Host.Post(fixture.Routing.Host.Token(), early), HttpStatusCode.OK);
        Assert.That((await View(fixture, r.ApprovalId)).Decision, Is.Null);
        await Status(await fixture.Routing.Host.Post(fixture.Routing.Host.Token(), TeamsApprovalFixture.Activity("fresh", r.ApprovalId)), HttpStatusCode.OK);
        Assert.That((await View(fixture, r.ApprovalId)).Decision.Answer, Is.EqualTo("yes"));
    }

    /// <summary>Checks current revocation, binding changes and expiry invalidate pending use.</summary>
    /// <param name="scenario">The invalidation mechanism.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase("revoked"), TestCase("uninstalled"), TestCase("binding"), TestCase("expired")]
    public async Task InvalidatedBindingCannotDispatch(string scenario) {
        using TeamsApprovalFixture fixture = await TeamsApprovalFixture.Create();
        TeamsApprovalRegistration r = fixture.Manifest();
        await Register(fixture, r);
        if (scenario == "revoked") await fixture.Database.Entities.Update<ApiKey>().Set(row => row.Enabled == false).Where(row => row.Id == fixture.Registrar.Id).ExecuteAsync();
        if (scenario == "uninstalled") await fixture.Database.Entities.Update<TeamsTarget>().Set(row => row.Installed == false).ExecuteAsync();
        if (scenario == "binding") { fixture.Configuration["Teams:Approval:ApproverBindingRevision"] = "v2"; fixture.Restart(); }
        if (scenario == "expired") fixture.Clock.Now = DateTimeOffset.FromUnixTimeSeconds(r.ExpiresAt);
        Assert.That((await View(fixture, r.ApprovalId)).Eligibility.Valid, Is.False);
        await Status(await Dispatch(fixture, r.ApprovalId), scenario == "expired" ? HttpStatusCode.Gone : HttpStatusCode.Conflict);
        Assert.That(fixture.Routing.Host.Connector.Methods, Is.Empty);
    }

    /// <summary>Checks absence of approval configuration keeps private routes unavailable to ordinary keys.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test]
    public async Task DisabledByDefault() {
        using TeamsApprovalFixture fixture = await TeamsApprovalFixture.Create();
        fixture.Configuration["Teams:Approval:Enabled"] = "false";
        fixture.Restart();
        await Status(await fixture.Send(HttpMethod.Post, "", fixture.Registrar, "{malformed"), HttpStatusCode.Forbidden);
        Assert.That(fixture.Routing.Host.Connector.Methods, Is.Empty);
    }
    /// <summary>Pins the complete v1 tuple against an independently computed UTF8/u32BE golden digest.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test]
    public async Task RegistrationHashGoldenVector() {
        using TeamsApprovalFixture fixture = await TeamsApprovalFixture.Create();
        fixture.Clock.Now = DateTimeOffset.FromUnixTimeSeconds(1700000000);
        TeamsApprovalRegistration r = fixture.Manifest();
        r.ApprovalId = "12345678-1234-4234-8234-123456789abc";
        r.EffectId = "87654321-4321-4321-9321-cba987654321";
        r.RecordJson = "{ \"kind\":\"controlled-effect-check\",\"text\":\"ü\" }";
        r.RecordHash = "8c497ccf888ffa394781dd5cb4e70e328b2700aac115f1b8b9e3161f0b5f5899";
        r.Test.ReceiptJson = "{\"operationKey\":\"fixture-operation\",\"recordHash\":\"" + r.RecordHash + "\",\"receiptId\":\"receipt-ü\",\"status\":\"appended\"}";
        r.Test.ReceiptHash = TeamsApprovalCodec.TextHash(r.Test.ReceiptJson);
        Assert.That((await Register(fixture, r)).RegistrationHash,
            Is.EqualTo("43f552e34b8f21d0f3a02bfbd75fe3713bfc97e42ab5413b6b27e752afeff72b"));
        r.TaskId = "different-task";
        Assert.That(TeamsApprovalCodec.RegistrationHash(r), Is.Not.EqualTo("43f552e34b8f21d0f3a02bfbd75fe3713bfc97e42ab5413b6b27e752afeff72b"));
    }

    /// <summary>Checks all immutable registration commitments reject same-ID replacement.</summary>
    /// <param name="field">The changed typed commitment.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase("effect"), TestCase("task"), TestCase("request"), TestCase("presentation"), TestCase("intent"), TestCase("code"),
     TestCase("profile"), TestCase("adapter"), TestCase("target-hash"), TestCase("test-hash"), TestCase("target"), TestCase("test-target"),
     TestCase("purpose"), TestCase("isolation"), TestCase("expiry"), TestCase("test-time"), TestCase("receipt")]
    public async Task ImmutableRegistrationRejectsChangedCommitments(string field) {
        using TeamsApprovalFixture fixture = await TeamsApprovalFixture.Create();
        TeamsApprovalRegistration r = fixture.Manifest();
        await Register(fixture, r);
        string hash = new('c', 64);
        if (field == "effect") r.EffectId = Guid.NewGuid().ToString("D");
        if (field == "task") r.TaskId = "changed";
        if (field == "request") r.RequestHash = hash;
        if (field == "presentation") r.PresentationHash = hash;
        if (field == "intent") r.IntentHash = hash;
        if (field == "code") r.CodeHash = hash;
        if (field == "profile") r.ProfileHash = hash;
        if (field == "adapter") r.AdapterRevision = "changed";
        if (field == "target-hash") r.TargetBindingHash = hash;
        if (field == "test-hash") r.TestBindingHash = hash;
        if (field == "target") r.RealTarget.Url += "/changed";
        if (field == "test-target") r.TestTarget.Url += "/changed";
        if (field == "purpose") r.RealTarget.Purpose = "changed";
        if (field == "isolation") r.TestTarget.IsolationLabel = "changed";
        if (field == "expiry") r.ExpiresAt -= 1;
        if (field == "test-time") r.Test.CompletedAt -= 1;
        if (field == "receipt") { r.Test.ReceiptJson = r.Test.ReceiptJson.Replace("receipt-1", "receipt-2"); r.Test.ReceiptHash = TeamsApprovalCodec.TextHash(r.Test.ReceiptJson); }
        await Status(await fixture.Send(HttpMethod.Post, "", fixture.Registrar, Json.WriteString(r)), HttpStatusCode.Conflict);
        Assert.That(fixture.Routing.Host.Connector.Methods, Is.Empty);
    }

    /// <summary>Checks accepted-but-unsaved Connector outcomes remain unknown and cannot resend or approve.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test]
    public async Task AcceptancePersistenceFailureNeverRetries() {
        using TeamsApprovalFixture fixture = await TeamsApprovalFixture.Create();
        TeamsApprovalRegistration r = fixture.Manifest();
        await Register(fixture, r);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Routing.Host.Connector.ResponseBarrier = release.Task;
        Task<HttpResponseMessage> send = Dispatch(fixture, r.ApprovalId);
        await fixture.Routing.Host.Connector.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        fixture.StoreProbe.FailApprovalUpdates = true;
        release.SetResult();
        await Status(await send, HttpStatusCode.BadGateway);
        fixture.StoreProbe.FailApprovalUpdates = false;
        fixture.Clock.Now += TimeSpan.FromSeconds(20);
        Assert.That((await View(fixture, r.ApprovalId)).Send.State, Is.EqualTo("unknown"));
        await Status(await Dispatch(fixture, r.ApprovalId), HttpStatusCode.Conflict);
        await Status(await fixture.Routing.Host.Post(fixture.Routing.Host.Token(), TeamsApprovalFixture.Activity("unknown-click", r.ApprovalId)), HttpStatusCode.OK);
        Assert.That((await View(fixture, r.ApprovalId)).Decision, Is.Null);
        Assert.That(fixture.Routing.Host.Connector.Methods, Has.Count.EqualTo(1));
    }

    /// <summary>Checks duplicate native outbound IDs cannot authorize a different registered card.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test]
    public async Task DuplicateOutboundCardIdCannotDecide() {
        using TeamsApprovalFixture fixture = await TeamsApprovalFixture.Create();
        TeamsApprovalRegistration first = fixture.Manifest();
        TeamsApprovalRegistration second = fixture.Manifest();
        await Register(fixture, first);
        await Register(fixture, second);
        await Status(await Dispatch(fixture, first.ApprovalId), HttpStatusCode.OK);
        await Status(await Dispatch(fixture, second.ApprovalId), HttpStatusCode.BadGateway);
        await Status(await Dispatch(fixture, second.ApprovalId), HttpStatusCode.Conflict);
        await Status(await fixture.Routing.Host.Post(fixture.Routing.Host.Token(), TeamsApprovalFixture.Activity("duplicate-card", second.ApprovalId)), HttpStatusCode.OK);
        Assert.That((await View(fixture, second.ApprovalId)).Decision, Is.Null);
        Assert.That(fixture.Routing.Host.Connector.Methods, Has.Count.EqualTo(2));
    }

    /// <summary>Checks retention cleanup deletes only expired audit rows and preserves live requests.</summary>
    /// <returns>The asynchronous check.</returns>
    [Test]
    public async Task RetentionCleanupPreservesLiveRequests() {
        using TeamsApprovalFixture fixture = await TeamsApprovalFixture.Create();
        TeamsApprovalRegistration prior = fixture.Manifest();
        await Register(fixture, prior);
        fixture.Clock.Now = DateTimeOffset.FromUnixTimeSeconds(prior.ExpiresAt).AddDays(30);
        TeamsApprovalRegistration current = fixture.Manifest();
        await Register(fixture, current);
        await Status(await fixture.Send(HttpMethod.Get, "/" + prior.ApprovalId, fixture.Verifier), HttpStatusCode.NotFound);
        Assert.That((await View(fixture, current.ApprovalId)).Eligibility.Valid, Is.True);
        Assert.That(await fixture.Database.Entities.Load<TeamsApprovalRequest>(DB.Count()).ExecuteScalarAsync<long>(), Is.EqualTo(1));
    }

    /// <summary>Checks native opaque IDs remain complete and an oversized proof is rejected without clipping.</summary>
    /// <param name="length">The synthetic native Aad identifier length.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase(1024), TestCase(17000)]
    public async Task NativeProofRetainsCompleteIdsOrFailsClosed(int length) {
        using TeamsApprovalFixture fixture = await TeamsApprovalFixture.Create();
        string nativeId = new('n', length);
        fixture.Configuration["Teams:Approval:AadObjectId"] = nativeId;
        fixture.Restart();
        Dictionary<string, object?> seed = TeamsApprovalFixture.Activity("new-native-id");
        ((Dictionary<string, object>)seed["from"]!)["aadObjectId"] = nativeId;
        await Status(await fixture.Routing.Host.Post(fixture.Routing.Host.Token(), seed), HttpStatusCode.OK);
        TeamsApprovalRegistration r = fixture.Manifest();
        await Register(fixture, r);
        await Status(await Dispatch(fixture, r.ApprovalId), HttpStatusCode.OK);
        Dictionary<string, object?> click = TeamsApprovalFixture.Activity("large-native-click", r.ApprovalId);
        ((Dictionary<string, object>)click["from"]!)["aadObjectId"] = nativeId;
        await Status(await fixture.Routing.Host.Post(fixture.Routing.Host.Token(), click), HttpStatusCode.OK);
        TeamsApprovalView view = await View(fixture, r.ApprovalId);
        Assert.That(view.Decision.Native.AadObjectId, Is.EqualTo(nativeId));
        HttpResponseMessage response = await fixture.Send(HttpMethod.Get,
            "/" + r.ApprovalId + "/decisions/" + view.Decision.DecisionRef, fixture.Verifier);
        if (length > 16000)
            await Status(response, HttpStatusCode.Conflict);
        else {
            TeamsApprovalProof proof = await Read<TeamsApprovalProof>(response);
            Assert.That(proof.Decision.Native.AadObjectId, Is.EqualTo(nativeId));
            Assert.That(Encoding.UTF8.GetByteCount(Json.WriteString(proof)), Is.LessThanOrEqualTo(16 * 1024));
        }
    }

}
