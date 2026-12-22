using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Backend.tests.Fixtures;
using Pooshit.Http.Paths;
using Pooshit.Json;

namespace Backend.tests.Tests;

/// <summary>Pins the Teams reply wire contract and the stored reply state across releases.</summary>
[TestFixture, Parallelizable]
public sealed class TeamsReplyWireTests {
    const string First = "11111111-1111-4111-8111-111111111111";
    const string Second = "22222222-2222-4222-8222-222222222222";
    const string Third = "33333333-3333-4333-8333-333333333333";
    const string FileSha = "03d8d95e5c5e4e1eb71cd54c1848993c1cca86091193bdf503e9e47003bda4a9";
    static readonly byte[] FileBytes = Encoding.UTF8.GetBytes("stored report");

    static async Task<long> Seed(TeamsRoutingFixture fixture) {
        Dictionary<string, object?> wire = TeamsWebhookFixture.Activity();
        wire["conversation"] = new Dictionary<string, object> { ["id"] = "personal-1", ["conversationType"] = "personal" };
        using HttpResponseMessage response = await fixture.Host.PostBody(fixture.Host.Token(), Body(Json.WriteString(wire)));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
        return 1;
    }

    static StringContent Body(string json) => new(json, Encoding.UTF8, "application/json");

    static string Descriptor(string name = "report.pdf") => $$"""{"name":"{{name}}","contentType":"application/pdf","size":{{FileBytes.Length}},"sha256":"{{Convert.ToHexString(SHA256.HashData(FileBytes)).ToLowerInvariant()}}"}""";

    static MultipartFormDataContent Form(string descriptor) {
        MultipartFormDataContent form = new();
        form.Add(Body(descriptor), "metadata");
        form.Add(new ByteArrayContent(FileBytes), "file", "report.pdf");
        return form;
    }

    static async Task<string> Exchange(TeamsRoutingFixture fixture, HttpMethod method, string path, HttpContent? content = null) {
        using HttpResponseMessage response = await fixture.Host.Send(method, path, fixture.UserToken(fixture.Database.RecipientId), content);
        string body = await response.Content.ReadAsStringAsync();
        body = Regex.Replace(body, "\"expiresAt\":[0-9]+", "\"expiresAt\":0");
        return $"{(int)response.StatusCode} {body}";
    }

    static Task<string> Post(TeamsRoutingFixture fixture, long message, string json) =>
        Exchange(fixture, HttpMethod.Post, Rest.Path("api/messages", message, "replies"), Body(json));

    static Task<string> Get(TeamsRoutingFixture fixture, long message, string id) =>
        Exchange(fixture, HttpMethod.Get, Rest.Path("api/messages", message, "replies", id));

    static Task<string> Put(TeamsRoutingFixture fixture, long message, string id, HttpContent content) =>
        Exchange(fixture, HttpMethod.Put, Rest.Path("api/messages", message, "replies", id, "file"), content);

    static async Task<List<string>> TextScenario(TeamsRoutingFixture fixture, long message, string format) {
        string Payload(string id, string text) => $$"""{"replyId":"{{id}}",{{format}}"body":"{{text}}"}""";
        List<string> log = [
            await Get(fixture, message, First),
            await Post(fixture, message, Payload(First, "answer")),
            await Post(fixture, message, Payload(First, "answer")),
            await Post(fixture, message, Payload(First, "other")),
            await Get(fixture, message, First)
        ];
        fixture.Host.Connector.Status = HttpStatusCode.Forbidden;
        fixture.Host.Connector.ResponseBody = """{"error":{"code":"BotNotInConversationRoster","message":"refused"}}""";
        log.Add(await Post(fixture, message, Payload(Second, "answer")));
        log.Add(await Get(fixture, message, Second));
        fixture.Host.Connector.Status = HttpStatusCode.InternalServerError;
        log.Add(await Post(fixture, message, Payload(Third, "answer")));
        log.Add(await Get(fixture, message, Third));
        log.Add(await Post(fixture, message, Payload(Third, "answer")));
        log.Add($"sent {fixture.Host.Connector.Bodies.Count}");
        return log;
    }

    static async Task<List<string>> FileScenario(TeamsRoutingFixture fixture, long message) {
        string Payload(string id, string text, string name = "report.pdf") => $$"""{"replyId":"{{id}}","format":"file","body":"{{text}}","file":{{Descriptor(name)}}}""";
        return [
            await Post(fixture, message, Payload(First, "see file")),
            await Put(fixture, message, First, Form(Descriptor())),
            await Put(fixture, message, First, Form(Descriptor())),
            await Put(fixture, message, First, Form(Descriptor("other.pdf"))),
            await Get(fixture, message, First),
            await Post(fixture, message, Payload(First, "see file", "other.pdf")),
            await Post(fixture, message, Payload(First, "see file")),
            await Post(fixture, message, Payload(First, "see file")),
            await Post(fixture, message, Payload(First, "changed")),
            await Post(fixture, message, $$"""{"replyId":"{{First}}","body":"see file"}"""),
            await Get(fixture, message, First),
            await Put(fixture, message, First, Form(Descriptor())),
            await Post(fixture, message, $$"""{"replyId":"{{Second}}","body":"text"}"""),
            await Put(fixture, message, Second, Form(Descriptor())),
            await Post(fixture, message, Payload(Second, "see file")),
            $"sent {fixture.Host.Connector.Bodies.Count}"
        ];
    }

    static async Task<List<string>> RefusalScenario(TeamsRoutingFixture fixture, long message) => [
        await Post(fixture, message, """{"replyId":"nonsense","body":"text"}"""),
        await Post(fixture, message, """{"body":"text"}"""),
        await Post(fixture, message, $$"""{"replyId":"{{First}}","body":" "}"""),
        await Post(fixture, message, $$"""{"replyId":"{{First}}","format":"html","body":"text"}"""),
        await Post(fixture, message, "null"),
        await Post(fixture, 999, $$"""{"replyId":"{{First}}","body":"text"}"""),
        await Post(fixture, 999, """{"replyId":"nonsense","body":"text"}"""),
        await Get(fixture, message, "nonsense"),
        await Get(fixture, message, Guid.Empty.ToString("D")),
        await Get(fixture, 999, First),
        await Put(fixture, message, Guid.Empty.ToString("D"), Form(Descriptor())),
        await Put(fixture, 999, Guid.Empty.ToString("D"), Form(Descriptor())),
        await Put(fixture, message, Guid.Empty.ToString("D"), Body(Descriptor())),
        await Put(fixture, 999, First, Form(Descriptor())),
        await Put(fixture, 999, First, Body(Descriptor())),
        await Put(fixture, message, First, Body(Descriptor())),
        await Put(fixture, message, First, Form("{")),
        await Put(fixture, message, First, Form(Descriptor("..\\\\x"))),
        await Exchange(fixture, HttpMethod.Put, Rest.PathQuery(new QueryParameters("x", "1"), "api/messages", message, "replies", First, "file"), Form(Descriptor())),
        $"sent {fixture.Host.Connector.Bodies.Count}"
    ];

    static string[] Expected(string scenario) => scenario switch {
        "plain" => [
            """404 {"code":"data_entitynotfound","text":"'Message' with id '1' not found"}""",
            $$"""200 {"replyId":"{{First}}","messageId":1,"transport":"teams","state":"sent","outboundActivityId":"setup-reply"}""",
            $$"""200 {"replyId":"{{First}}","messageId":1,"transport":"teams","state":"sent","outboundActivityId":"setup-reply"}""",
            """409 {"code":"reply_conflict","text":"This reply UUID already identifies different text."}""",
            $$"""200 {"replyId":"{{First}}","messageId":1,"transport":"teams","state":"sent","outboundActivityId":"setup-reply"}""",
            """502 {"code":"reply_failed","text":"The Connector definitively rejected the reply; an explicit retry is permitted."}""",
            $$"""200 {"replyId":"{{Second}}","messageId":1,"transport":"teams","state":"failed"}""",
            """502 {"code":"reply_outcome_unknown","text":"The external reply outcome is unknown. Inspect reply status and reconcile externally; do not resend."}""",
            $$"""200 {"replyId":"{{Third}}","messageId":1,"transport":"teams","state":"unknown"}""",
            """409 {"code":"reply_outcome_unknown","text":"This reply is in progress or uncertain. Inspect its receipt; do not resend."}""",
            "sent 3"
        ],
        "formatted" => [
            """404 {"code":"data_entitynotfound","text":"'Message' with id '1' not found"}""",
            $$"""200 {"replyId":"{{First}}","messageId":1,"transport":"teams","state":"sent","outboundActivityId":"setup-reply"}""",
            $$"""200 {"replyId":"{{First}}","messageId":1,"transport":"teams","state":"sent","outboundActivityId":"setup-reply"}""",
            """409 {"code":"reply_conflict","text":"This reply UUID already identifies a different payload."}""",
            $$"""200 {"replyId":"{{First}}","messageId":1,"transport":"teams","state":"sent","outboundActivityId":"setup-reply"}""",
            """502 {"teamsStatus":403,"teamsCode":"BotNotInConversationRoster","code":"teams-rejected","text":"The Teams send did not produce a confirmed receipt. Inspect its saved state before any explicit retry."}""",
            $$"""200 {"replyId":"{{Second}}","messageId":1,"transport":"teams","state":"failed"}""",
            """502 {"teamsStatus":500,"teamsCode":"BotNotInConversationRoster","code":"teams-rejected","text":"The Teams send did not produce a confirmed receipt. Inspect its saved state before any explicit retry."}""",
            $$"""200 {"replyId":"{{Third}}","messageId":1,"transport":"teams","state":"unknown"}""",
            """409 {"code":"reply_outcome_unknown","text":"This reply is in progress or uncertain. Inspect its receipt; do not resend."}""",
            "sent 3"
        ],
        "file" => [
            """409 {"code":"file-not-staged","text":"Stage exact file bytes under this UUID first."}""",
            $$"""200 {"stage":"ready","expiresAt":0,"uploadConfirmed":false,"name":"report.pdf","contentType":"application/pdf","size":13,"sha256":"{{FileSha}}"}""",
            $$"""200 {"stage":"ready","expiresAt":0,"uploadConfirmed":false,"name":"report.pdf","contentType":"application/pdf","size":13,"sha256":"{{FileSha}}"}""",
            """409 {"code":"file-conflict","text":"The UUID already identifies another file."}""",
            """404 {"code":"data_entitynotfound","text":"'Message' with id '1' not found"}""",
            """409 {"code":"file-conflict","text":"The UUID identifies another immutable file request."}""",
            $$$"""200 {"replyId":"{{{First}}}","messageId":1,"transport":"teams","state":"pending","file":{"stage":"consent-pending","expiresAt":0,"uploadConfirmed":false,"name":"report.pdf","contentType":"application/pdf","size":13,"sha256":"{{{FileSha}}}"}}""",
            $$$"""200 {"replyId":"{{{First}}}","messageId":1,"transport":"teams","state":"pending","file":{"stage":"consent-pending","expiresAt":0,"uploadConfirmed":false,"name":"report.pdf","contentType":"application/pdf","size":13,"sha256":"{{{FileSha}}}"}}""",
            """409 {"code":"file-conflict","text":"The UUID identifies another immutable file request."}""",
            """409 {"code":"file-conflict","text":"The UUID identifies a staged file operation."}""",
            $$$"""200 {"replyId":"{{{First}}}","messageId":1,"transport":"teams","state":"pending","file":{"stage":"consent-pending","expiresAt":0,"uploadConfirmed":false,"name":"report.pdf","contentType":"application/pdf","size":13,"sha256":"{{{FileSha}}}"}}""",
            $$"""200 {"stage":"consent-pending","expiresAt":0,"uploadConfirmed":false,"name":"report.pdf","contentType":"application/pdf","size":13,"sha256":"{{FileSha}}"}""",
            $$"""200 {"replyId":"{{Second}}","messageId":1,"transport":"teams","state":"sent","outboundActivityId":"setup-reply"}""",
            $$"""200 {"stage":"ready","expiresAt":0,"uploadConfirmed":false,"name":"report.pdf","contentType":"application/pdf","size":13,"sha256":"{{FileSha}}"}""",
            """409 {"code":"reply_conflict","text":"The UUID already identifies an operation. Inspect its receipt."}""",
            "sent 1"
        ],
        _ => [
            """400 {"code":"badparameter","text":"replyId must be a nonzero UUID. (Parameter 'value')"}""",
            """400 {"code":"badparameter","text":"replyId must be a nonzero UUID. (Parameter 'value')"}""",
            """400 {"code":"badparameter","text":"A reply must contain nonblank text of at most 16 KiB UTF-8. (Parameter 'body')"}""",
            """400 {"code":"invalid-body","text":"Supply one supported markdown or Adaptive Card payload."}""",
            """400 {"code":"badparameter","text":"Value cannot be null. (Parameter 'reply')"}""",
            """404 {"code":"data_entitynotfound","text":"'Message' with id '999' not found"}""",
            """400 {"code":"badparameter","text":"replyId must be a nonzero UUID. (Parameter 'value')"}""",
            """400 {"code":"badparameter","text":"replyId must be a nonzero UUID. (Parameter 'value')"}""",
            """400 {"code":"badparameter","text":"replyId must be a nonzero UUID. (Parameter 'value')"}""",
            """404 {"code":"data_entitynotfound","text":"'Message' with id '999' not found"}""",
            """400 {"code":"badparameter","text":"replyId must be a nonzero UUID. (Parameter 'replyId')"}""",
            """400 {"code":"badparameter","text":"replyId must be a nonzero UUID. (Parameter 'replyId')"}""",
            """400 {"code":"badparameter","text":"replyId must be a nonzero UUID. (Parameter 'replyId')"}""",
            """404 {"code":"data_entitynotfound","text":"'Message' with id '999' not found"}""",
            """404 {"code":"data_entitynotfound","text":"'Message' with id '999' not found"}""",
            """400 {"code":"invalid-file","text":"Supply bounded metadata followed by exactly one binary file part."}""",
            """400 {"code":"invalid-file","text":"Supply bounded metadata followed by exactly one binary file part."}""",
            """400 {"code":"invalid-file","text":"Supply a basename, MIME type, positive size and lowercase SHA256."}""",
            """400 {"code":"invalid-file","text":"Supply bounded metadata followed by exactly one binary file part."}""",
            "sent 0"
        ]
    };

    static void Store(TeamsRoutingDatabase database, string scenario, long message) {
        string hash = scenario switch {
            "plain" => "CF0E618D5F7DC9C2D552AC90F365EA009C0F969CA192FAE11910047CCF453D8F",
            "formatted" => "767E9E0161140F5D49C3172323F73969ED9F061FC3DD3F11829C75225D6799F4",
            _ => "916E0FF507DCA53A91E5E91BA0B1B9C6845EDF2470AD751B7D0C33CD7A95C242"
        };
        database.Entities.DBClient.NonQuery("INSERT INTO teamsmessagereply (messageid, replyid, bodyhash, state, outboundactivityid) " +
            $"VALUES ({message}, '{First}', '{hash}', 2, 'stored-activity')");
        if (scenario != "file")
            return;
        string data = $$$"""{"File":{"Name":"report.pdf","ContentType":"application/pdf","Size":13,"Sha256":"{{{FileSha}}}"},"Chunks":1,"Description":"see file","FinalActivityId":"stored-activity","UploadConfirmed":true}""";
        database.Entities.DBClient.NonQuery("INSERT INTO teamsfiletransfer (key, callerid, messageid, operationid, stage, bodyhash, attemptid, leaseuntil, expiresat, data) " +
            $"VALUES ('79BB959740C4A1F8DD54FBDF87665960FA1E0A6F24494D931F7C1C2B9B4838F1', {database.RecipientId}, {message}, '{First}', 'completed', '{hash}', 'stored', 0, 4102444800, '{data}')");
    }

    /// <summary>Every reply request answers with the recorded status and body.</summary>
    /// <param name="scenario">The request sequence.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase("plain"), TestCase("formatted"), TestCase("file"), TestCase("refusal"), Parallelizable]
    public async Task PostReply_TeamsMessage_KeepsStatusAndJson(string scenario) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        long message = await Seed(fixture);

        List<string> log = scenario switch {
            "plain" => await TextScenario(fixture, message, ""),
            "formatted" => await TextScenario(fixture, message, "\"format\":\"markdown\","),
            "file" => await FileScenario(fixture, message),
            _ => await RefusalScenario(fixture, message)
        };

        Assert.That(log, Is.EqualTo(Expected(scenario)));
    }

    /// <summary>A retry of a reply an earlier release stored returns that receipt without a second send.</summary>
    /// <param name="scenario">The payload kind.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase("plain"), TestCase("formatted"), TestCase("file"), Parallelizable]
    public async Task PostReply_FingerprintStoredBeforeMove_ReturnsReceipt(string scenario) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        long message = await Seed(fixture);
        Store(database, scenario, message);
        string Payload(string text) => scenario switch {
            "plain" => $$"""{"replyId":"{{First}}","body":"{{text}}"}""",
            "formatted" => $$"""{"replyId":"{{First}}","format":"markdown","body":"{{text}}"}""",
            _ => $$"""{"replyId":"{{First}}","format":"file","body":"{{text}}","file":{{Descriptor()}}}"""
        };
        string file = scenario == "file"
            ? $$$""","file":{"stage":"completed","expiresAt":0,"uploadConfirmed":true,"finalActivityId":"stored-activity","name":"report.pdf","contentType":"application/pdf","size":13,"sha256":"{{{FileSha}}}"}"""
            : "";
        string original = scenario == "file" ? "see file" : "answer";

        string repeated = await Post(fixture, message, Payload(original));
        string changed = await Post(fixture, message, Payload("changed"));

        Assert.That(repeated, Is.EqualTo($$"""200 {"replyId":"{{First}}","messageId":1,"transport":"teams","state":"sent"{{file}},"outboundActivityId":"stored-activity"}"""));
        Assert.That(changed, Does.StartWith("409 "));
        Assert.That(fixture.Host.Connector.Bodies, Is.Empty);
    }

    /// <summary>Every state number an earlier release stored keeps its receipt and retry rule.</summary>
    /// <param name="stored">The stored state number.</param>
    /// <param name="state">The receipt state it stands for.</param>
    /// <param name="retry">The status of a retry with the same payload.</param>
    /// <param name="sends">The sends the retry causes.</param>
    /// <returns>The asynchronous check.</returns>
    [TestCase(0, "pending", 409, 0), TestCase(1, "sending", 409, 0), TestCase(2, "sent", 200, 0),
     TestCase(3, "failed", 200, 1), TestCase(4, "unknown", 409, 0), Parallelizable]
    public async Task PostReply_StateStoredBeforeMove_KeepsMeaning(int stored, string state, int retry, int sends) {
        using TeamsRoutingDatabase database = await TeamsRoutingDatabase.CreateAsync(false);
        using TeamsRoutingFixture fixture = new(database);
        long message = await Seed(fixture);
        database.Entities.DBClient.NonQuery("INSERT INTO teamsmessagereply (messageid, replyid, bodyhash, state, attemptstartedat) " +
            $"VALUES ({message}, '{First}', 'CF0E618D5F7DC9C2D552AC90F365EA009C0F969CA192FAE11910047CCF453D8F', {stored}, 4102444800)");

        string receipt = await Get(fixture, message, First);
        string repeated = await Post(fixture, message, $$"""{"replyId":"{{First}}","body":"answer"}""");

        Assert.Multiple(() => {
            Assert.That(receipt, Does.StartWith("200 ").And.Contain($"\"state\":\"{state}\""));
            Assert.That(repeated, Does.StartWith($"{retry} "));
            Assert.That(fixture.Host.Connector.Bodies, Has.Count.EqualTo(sends));
        });
    }
}
