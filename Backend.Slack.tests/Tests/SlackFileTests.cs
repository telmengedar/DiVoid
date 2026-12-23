using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Backend.Models.Slack;
using Backend.tests.Fixtures;
using Pooshit.Http.Paths;
using Pooshit.Json;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Tokens;

namespace Backend.tests.Tests;

/// <summary>Files to and from Slack.</summary>
[TestFixture, Parallelizable]
public sealed class SlackFileTests {
    const string SendId = "5d8f2b1c-6a3e-4c97-9b04-7e1a2f8d3c60";
    const string Private = "https://files.slack.com/files-pri/T0OWN-F7/report.txt";

    static byte[] Content() => Encoding.UTF8.GetBytes("the quarterly numbers\n");

    static string Bearer() => "Bearer " + SlackFixture.BotToken;

    static Task<string> Key(SlackFixture fixture) =>
        fixture.Database.AddApiKeyAsync(fixture.RecipientId, SlackFixture.Pepper, "read", "write");

    static Dictionary<string, object> Descriptor(byte[]? bytes = null, string name = "report.txt") {
        bytes ??= Content();
        return new Dictionary<string, object> {
            ["name"] = name, ["contentType"] = "text/plain", ["size"] = bytes.Length, ["sha256"] = Convert.ToHexStringLower(SHA256.HashData(bytes))
        };
    }

    static string ReplyFile(long messageId) => Rest.Path(TestSetup.BaseUrl, "api/messages", messageId, "replies", SendId, "file");

    static string SendFile() => Rest.Path(TestSetup.BaseUrl, "api/slack/messages", SendId, "file");

    static Task<HttpResponseMessage> Stage(SlackFixture fixture, string key, string address, Dictionary<string, object>? descriptor = null,
        byte[]? bytes = null) {
        MultipartFormDataContent content = new();
        content.Add(new StringContent(Json.WriteString(descriptor ?? Descriptor()), Encoding.UTF8, "application/json"), "metadata");
        ByteArrayContent file = new(bytes ?? Content());
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        content.Add(file, "file", "payload");
        return fixture.SendAsync(HttpMethod.Put, address, key, content);
    }

    static Task<HttpResponseMessage> Post(SlackFixture fixture, string key, string address, Dictionary<string, object> payload) =>
        fixture.SendAsync(HttpMethod.Post, address, key, new StringContent(Json.WriteString(payload), Encoding.UTF8, "application/json"));

    static Task<HttpResponseMessage> Reply(SlackFixture fixture, string key, long messageId, string? description = null,
        Dictionary<string, object>? descriptor = null) {
        Dictionary<string, object> payload = new() { ["replyId"] = SendId, ["format"] = "file", ["file"] = descriptor ?? Descriptor() };
        if (description != null)
            payload["body"] = description;
        return Post(fixture, key, Rest.Path(TestSetup.BaseUrl, "api/messages", messageId, "replies"), payload);
    }

    static Task<HttpResponseMessage> Send(SlackFixture fixture, string key, Dictionary<string, object> target) =>
        Post(fixture, key, Rest.Path(TestSetup.BaseUrl, "api/slack/messages"), new Dictionary<string, object> {
            ["sendId"] = SendId, ["target"] = target, ["format"] = "file", ["file"] = Descriptor()
        });

    static async Task<Dictionary<string, object>> Read(HttpResponseMessage response) =>
        Json.Read<Dictionary<string, object>>(await response.Content.ReadAsStringAsync());

    static async Task<long> ChannelMessage(SlackFixture fixture, string channelType = "channel", string channel = SlackFixture.Channel) {
        Dictionary<string, object> received = fixture.Message(channel: channel);
        received["channel_type"] = channelType;
        return await fixture.DeliverAsync(received);
    }

    static Dictionary<string, object> Hosted(long size, string address = Private) => new() {
        ["id"] = "F7", ["name"] = "report.txt", ["mimetype"] = "text/plain", ["size"] = size, ["mode"] = "hosted",
        ["url_private"] = address, ["url_private_download"] = address
    };

    static async Task<long> FileMessage(SlackFixture fixture, Dictionary<string, object>? hosted = null) {
        Dictionary<string, object> received = fixture.Message();
        received["subtype"] = "file_share";
        received["files"] = new object[] { new Dictionary<string, object> { ["id"] = "F7", ["name"] = "report.txt" } };
        fixture.Slack.Files["F7"] = hosted ?? Hosted(Content().Length);
        return await fixture.DeliverAsync(received);
    }

    static void Serve(SlackFixture fixture, byte[] bytes) =>
        fixture.Slack.FileHost = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };

    static Task<HttpResponseMessage> Fetch(SlackFixture fixture, string key, long messageId, int index = 0) =>
        fixture.GetAsync(Rest.Path(TestSetup.BaseUrl, "api/messages", messageId, "slack", "attachments", index, "content"), key);

    [Test, Parallelizable]
    [Description("Staging sends the exact bytes to the upload address without the token and shows nothing in Slack.")]
    public async Task PutFile_Reply_UploadsWithoutShowing() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        string key = await Key(fixture);
        long message = await ChannelMessage(fixture);

        HttpResponseMessage response = await Stage(fixture, key, ReplyFile(message));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
        Assert.That((await Read(response))["sha256"], Is.EqualTo(Descriptor()["sha256"]));
        Assert.That(fixture.Slack.Uploads.Single(), Is.EqualTo(Content()));
        Assert.That(fixture.Slack.Requests.Single(request => request.Address.Host == "files.slack.com").Authorization, Is.Empty);
        Assert.That(fixture.Slack.Calls.Single(call => call.Method == "files.getUploadURLExternal").Query,
            Does.Contain("filename=report.txt").And.Contain("length=" + Content().Length));
        Assert.That(fixture.Slack.Completions, Is.Empty);
        HttpResponseMessage receipt = await fixture.GetAsync(Rest.Path(TestSetup.BaseUrl, "api/messages", message, "replies", SendId), key);
        Assert.That((await Read(receipt))["state"], Is.EqualTo("pending"));
    }

    [Test, Parallelizable]
    [Description("A file reply to a channel message completes the upload in the thread, once per UUID.")]
    public async Task PostReply_FileToChannelMessage_CompletesInTheThreadOnce() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        string key = await Key(fixture);
        long message = await ChannelMessage(fixture);
        string ts = (string)((Dictionary<string, object>)Json.Read<Dictionary<string, object>>(
            (await fixture.RecordsAsync())[0].Payload)["event"])["ts"];
        await Stage(fixture, key, ReplyFile(message));

        HttpResponseMessage response = await Reply(fixture, key, message, "here you are");
        HttpResponseMessage repeated = await Reply(fixture, key, message, "here you are");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
        Dictionary<string, object> receipt = await Read(response);
        Assert.That(receipt["state"], Is.EqualTo("sent"));
        Assert.That(((Dictionary<string, object>)receipt["file"])["name"], Is.EqualTo("report.txt"));
        Assert.That((await Read(repeated))["state"], Is.EqualTo("sent"));
        Dictionary<string, object> completion = Json.Read<Dictionary<string, object>>(fixture.Slack.Completions.Single());
        Assert.That(new[] { completion["channel_id"], completion["thread_ts"], completion["initial_comment"] },
            Is.EqualTo(new object[] { SlackFixture.Channel, ts, "here you are" }));
        Dictionary<string, object> file = (Dictionary<string, object>)((object[])completion["files"]).Single();
        Assert.That(new[] { file["id"], file["title"] }, Is.EqualTo(new object[] { "F1", "report.txt" }));
        Assert.That(fixture.Slack.Posts, Is.Empty);
    }

    [Test, Parallelizable]
    [Description("A file reply to a direct message is flat and, without description, carries no comment.")]
    public async Task PostReply_FileToDirectMessage_CompletesFlat() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        string key = await Key(fixture);
        long message = await ChannelMessage(fixture, "im", "D0DIRECT");
        await Stage(fixture, key, ReplyFile(message));

        HttpResponseMessage response = await Reply(fixture, key, message);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
        Dictionary<string, object> completion = Json.Read<Dictionary<string, object>>(fixture.Slack.Completions.Single());
        Assert.That(completion["channel_id"], Is.EqualTo("D0DIRECT"));
        Assert.That(completion.Keys, Has.None.EqualTo("thread_ts").And.None.EqualTo("initial_comment"));
    }

    [Test, Parallelizable]
    [Description("A staged file reaches a person through the opened conversation, and a conversation directly.")]
    [TestCase("userId", SlackFixture.Member, "D" + SlackFixture.Member, 1)]
    [TestCase("conversationId", SlackFixture.Channel, SlackFixture.Channel, 0)]
    public async Task PostMessage_StagedFile_ArrivesAtTheTarget(string field, string value, string conversation, int openings) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        string key = await Key(fixture);
        HttpResponseMessage staged = await Stage(fixture, key, SendFile());

        HttpResponseMessage response = await Send(fixture, key, new Dictionary<string, object> { [field] = value });

        Assert.That(staged.StatusCode, Is.EqualTo(HttpStatusCode.OK), await staged.Content.ReadAsStringAsync());
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
        Dictionary<string, object> receipt = await Read(response);
        Assert.That(new[] { receipt["state"], receipt["conversationId"] }, Is.EqualTo(new object[] { "sent", conversation }));
        Assert.That(((Dictionary<string, object>)receipt["file"])["sha256"], Is.EqualTo(Descriptor()["sha256"]));
        Assert.That(Json.Read<Dictionary<string, object>>(fixture.Slack.Completions.Single())["channel_id"], Is.EqualTo(conversation));
        Assert.That(fixture.Slack.Openings, Has.Length.EqualTo(openings));
    }

    [Test, Parallelizable]
    [Description("A claimed send keeps its file: staging again is refused without asking Slack.")]
    public async Task PutFile_SendAlreadyClaimed_Returns409([Values("sent", "unknown")] string state, [Values(false, true)] bool postgres) {
        using SlackFixture fixture = await SlackFixture.CreateAsync(postgres);
        string key = await Key(fixture);
        long message = await ChannelMessage(fixture);
        await Stage(fixture, key, ReplyFile(message));
        if (state == "unknown")
            fixture.Slack.Fail("files.completeUploadExternal", "internal_error");
        await Reply(fixture, key, message);
        Assert.That((await fixture.DeliveriesAsync()).Single().State.ToString().ToLowerInvariant(), Is.EqualTo(state));

        HttpResponseMessage response = await Stage(fixture, key, ReplyFile(message));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), await response.Content.ReadAsStringAsync());
        Assert.That((await Read(response))["code"], Is.EqualTo("file_claimed"));
        Assert.That(fixture.Slack.Uploads, Has.Length.EqualTo(1));
        Assert.That((await fixture.DeliveriesAsync()).Single().FileId, Is.EqualTo("F1"));
    }

    [Test, Parallelizable]
    [Description("After a send Slack rejected, staging again replaces the upload and the same UUID sends the new one.")]
    public async Task PutFile_AfterFailedSend_ReplacesTheUpload([Values(false, true)] bool postgres) {
        using SlackFixture fixture = await SlackFixture.CreateAsync(postgres);
        string key = await Key(fixture);
        long message = await ChannelMessage(fixture);
        await Stage(fixture, key, ReplyFile(message));
        fixture.Slack.Fail("files.completeUploadExternal", "file_not_found");
        HttpResponseMessage failed = await Reply(fixture, key, message);
        fixture.Slack.Overrides.Clear();

        HttpResponseMessage staged = await Stage(fixture, key, ReplyFile(message));
        HttpResponseMessage response = await Reply(fixture, key, message);

        Assert.That((await Read(failed))["code"], Is.EqualTo("reply_failed"));
        Assert.That(staged.StatusCode, Is.EqualTo(HttpStatusCode.OK), await staged.Content.ReadAsStringAsync());
        Assert.That((await Read(response))["state"], Is.EqualTo("sent"));
        Assert.That(fixture.Slack.Completions.Select(body => Json.Read<Dictionary<string, object>>(body))
                .Select(body => ((Dictionary<string, object>)((object[])body["files"])[0])["id"]),
            Is.EqualTo(new object[] { "F1", "F2" }));
    }

    [Test, Parallelizable]
    [Description("A UUID keeps the file it was staged with: another file, or a text under it, conflicts and sends nothing.")]
    public async Task PutFile_OtherPayloadUnderStagedUuid_Returns409() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        string key = await Key(fixture);
        long message = await ChannelMessage(fixture);
        byte[] other = Encoding.UTF8.GetBytes("other");
        await Stage(fixture, key, ReplyFile(message));

        HttpResponseMessage restaged = await Stage(fixture, key, ReplyFile(message), Descriptor(other), other);
        HttpResponseMessage sent = await Reply(fixture, key, message, descriptor: Descriptor(other));
        HttpResponseMessage text = await Post(fixture, key, Rest.Path(TestSetup.BaseUrl, "api/messages", message, "replies"),
            new Dictionary<string, object> { ["replyId"] = SendId, ["body"] = "words" });

        foreach (HttpResponseMessage response in new[] { restaged, sent, text }) {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), await response.Content.ReadAsStringAsync());
            Assert.That((await Read(response))["code"], Is.EqualTo("reply_conflict"));
        }
        Assert.That(fixture.Slack.Completions, Is.Empty);
        Assert.That(fixture.Slack.Posts, Is.Empty);
    }

    [Test, Parallelizable]
    [Description("A file reply without a staged file sends nothing and leaves the UUID free.")]
    public async Task PostReply_FileNotStaged_Returns409() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        string key = await Key(fixture);
        long message = await ChannelMessage(fixture);

        HttpResponseMessage response = await Reply(fixture, key, message);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), await response.Content.ReadAsStringAsync());
        Assert.That((await Read(response))["code"], Is.EqualTo("file_not_staged"));
        Assert.That(await fixture.DeliveriesAsync(), Is.Empty);
        Assert.That(fixture.Slack.Completions, Is.Empty);
    }

    [Test, Parallelizable]
    [Description("A description or file name which could notify somebody undeclared is refused and nothing is shown.")]
    [TestCase("@channel look", "report.txt")]
    [TestCase("<!here> look", "report.txt")]
    [TestCase("<@U0MEMBER> look", "report.txt")]
    [TestCase("<at>Ada</at> look", "report.txt")]
    [TestCase("look", "@everyone.txt")]
    public async Task PostReply_FileDescriptionNotifying_IsRejected(string description, string name) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        string key = await Key(fixture);
        long message = await ChannelMessage(fixture);
        HttpResponseMessage staged = await Stage(fixture, key, ReplyFile(message), Descriptor(name: name));
        Assert.That(staged.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        HttpResponseMessage response = await Reply(fixture, key, message, description, Descriptor(name: name));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), await response.Content.ReadAsStringAsync());
        Assert.That((await Read(response))["code"], Is.EqualTo("mention-mismatch"));
        Assert.That(fixture.Slack.Completions, Is.Empty);
    }

    [Test, Parallelizable]
    [Description("A file takes no card and no mentions.")]
    [TestCase("card")]
    [TestCase("mentions")]
    public async Task PostReply_FileWithCardOrMentions_IsRejected(string field) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        string key = await Key(fixture);
        long message = await ChannelMessage(fixture);
        await Stage(fixture, key, ReplyFile(message));
        Dictionary<string, object> payload = new() { ["replyId"] = SendId, ["format"] = "file", ["file"] = Descriptor() };
        payload[field] = field == "card"
            ? new Dictionary<string, object> { ["text"] = "t" }
            : new object[] { new Dictionary<string, object> { ["id"] = SlackFixture.Member, ["name"] = "Ada" } };

        HttpResponseMessage response = await Post(fixture, key, Rest.Path(TestSetup.BaseUrl, "api/messages", message, "replies"), payload);

        Assert.That((await Read(response))["code"], Is.EqualTo("invalid-body"));
        Assert.That(fixture.Slack.Completions, Is.Empty);
    }

    [Test, Parallelizable]
    [Description("Bytes which are not the declared file are refused and nothing is staged.")]
    [TestCase("other-content-same-length")]
    [TestCase("shorter")]
    [TestCase("longer")]
    public async Task PutFile_BytesNotMatchingDescriptor_Returns400(string difference) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        string key = await Key(fixture);
        byte[] declared = Content();
        byte[] bytes = difference switch {
            "shorter" => declared[..^1],
            "longer" => [.. declared, 1],
            _ => [.. declared[..^1], (byte)'!']
        };

        HttpResponseMessage response = await Stage(fixture, key, SendFile(), Descriptor(declared), bytes);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), await response.Content.ReadAsStringAsync());
        Assert.That((await Read(response))["code"], Is.EqualTo("invalid-file"));
        Assert.That(fixture.Slack.Calls.Select(call => call.Method), Does.Contain("files.getUploadURLExternal"));
        Assert.That(await fixture.DeliveriesAsync(), Is.Empty);
    }

    [Test, Parallelizable]
    [Description("A description which cannot be staged is refused before Slack is asked.")]
    [TestCase("name", "../report.txt", HttpStatusCode.BadRequest, "invalid-file")]
    [TestCase("name", "..", HttpStatusCode.BadRequest, "invalid-file")]
    [TestCase("name", " ", HttpStatusCode.BadRequest, "invalid-file")]
    [TestCase("contentType", "text/*", HttpStatusCode.BadRequest, "invalid-file")]
    [TestCase("contentType", "text", HttpStatusCode.BadRequest, "invalid-file")]
    [TestCase("sha256", "ABC", HttpStatusCode.BadRequest, "invalid-file")]
    [TestCase("size", 0, HttpStatusCode.BadRequest, "invalid-file")]
    [TestCase("size", 62586881, HttpStatusCode.RequestEntityTooLarge, "file_too_large")]
    public async Task PutFile_UnusableDescriptor_IsRejected(string field, object value, HttpStatusCode status, string code) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        Dictionary<string, object> descriptor = Descriptor();
        descriptor[field] = value;

        HttpResponseMessage response = await Stage(fixture, await Key(fixture), SendFile(), descriptor);

        Assert.That(response.StatusCode, Is.EqualTo(status), await response.Content.ReadAsStringAsync());
        Assert.That((await Read(response))["code"], Is.EqualTo(code));
        Assert.That(fixture.Slack.Calls, Is.Empty);
    }

    [Test, Parallelizable]
    [Description("A failed upload stages nothing and says what Slack answered.")]
    [TestCase("target-refused", HttpStatusCode.BadGateway, "send_unavailable")]
    [TestCase("target-limited", HttpStatusCode.TooManyRequests, "send_rate_limited")]
    [TestCase("bytes-refused", HttpStatusCode.BadGateway, "send_unavailable")]
    [TestCase("no-answer", HttpStatusCode.BadGateway, "send_unavailable")]
    public async Task PutFile_SlackDoesNotTakeTheFile_StagesNothing(string failure, HttpStatusCode status, string code) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        switch (failure) {
            case "target-refused":
                fixture.Slack.Fail("files.getUploadURLExternal", "missing_scope");
                break;
            case "target-limited":
                fixture.Slack.Overrides["files.getUploadURLExternal"] = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests));
                break;
            case "bytes-refused":
                fixture.Slack.FileHost = _ => new HttpResponseMessage(HttpStatusCode.InternalServerError);
                break;
            default:
                fixture.Slack.Overrides["file-host"] = _ => throw new HttpRequestException("gone");
                break;
        }

        HttpResponseMessage response = await Stage(fixture, await Key(fixture), SendFile());

        Assert.That(response.StatusCode, Is.EqualTo(status), await response.Content.ReadAsStringAsync());
        Dictionary<string, object> body = await Read(response);
        Assert.That(body["code"], Is.EqualTo(code));
        if (failure == "target-refused")
            Assert.That(body["slackCode"], Is.EqualTo("missing_scope"));
        Assert.That(await fixture.DeliveriesAsync(), Is.Empty);
        Assert.That(fixture.Logs.Messages, Has.None.Contains("report.txt"));
    }

    [Test, Parallelizable]
    [Description("A completion Slack did not prove is never sent again, and a rate limited one may be repeated.")]
    [TestCase("no-file", "unknown")]
    [TestCase("limited", "failed")]
    public async Task PostReply_FileCompletionNotConfirmed_KeepsTheOutcome(string answer, string state) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        string key = await Key(fixture);
        long message = await ChannelMessage(fixture);
        await Stage(fixture, key, ReplyFile(message));
        fixture.Slack.Overrides["files.completeUploadExternal"] = _ => Task.FromResult(answer == "limited"
            ? new HttpResponseMessage(HttpStatusCode.TooManyRequests)
            : SlackApiHandler.Answer(new Dictionary<string, object> { ["ok"] = true, ["files"] = Array.Empty<object>() }));

        await Reply(fixture, key, message);

        Assert.That(fixture.Slack.Completions, Has.Length.EqualTo(1));
        HttpResponseMessage receipt = await fixture.GetAsync(Rest.Path(TestSetup.BaseUrl, "api/messages", message, "replies", SendId), key);
        Assert.That((await Read(receipt))["state"], Is.EqualTo(state));
    }

    [Test, Parallelizable]
    [Description("Only an allowed sender stages the file of a free send, and Slack is not asked for anybody else.")]
    public async Task PutFile_CallerNotAllowed_Returns403() {
        using SlackFixture fixture = await SlackFixture.CreateAsync(allowSender: false);

        HttpResponseMessage response = await Stage(fixture, await Key(fixture), SendFile());

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), await response.Content.ReadAsStringAsync());
        Assert.That(fixture.Slack.Calls, Is.Empty);
    }

    [Test, Parallelizable]
    [Description("A sender removed from the list while the bytes go up is refused and nothing is staged.")]
    public async Task PutFile_SenderRemovedDuringUpload_Returns403() {
        using SlackFixture fixture = await SlackFixture.CreateAsync(allowSender: false);
        long list = await fixture.AddSenderListAsync(fixture.RecipientId.ToString());
        fixture.Slack.Overrides["file-host"] = async _ => {
            await fixture.Database.SetContentAsync(list, "");
            return new HttpResponseMessage(HttpStatusCode.OK);
        };

        HttpResponseMessage response = await Stage(fixture, await Key(fixture), SendFile());

        Assert.That(fixture.Slack.Uploads, Has.Length.EqualTo(1));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), await response.Content.ReadAsStringAsync());
        Assert.That(await fixture.DeliveriesAsync(), Is.Empty);
    }

    [Test, Parallelizable]
    [Description("Only the recipient of the message stages a file under it.")]
    public async Task PutFile_NotTheRecipient_Returns404() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        long message = await ChannelMessage(fixture);
        long stranger = await fixture.Database.AddUserAsync("read", "write");
        string key = await fixture.Database.AddApiKeyAsync(stranger, SlackFixture.Pepper, "read", "write");

        HttpResponseMessage response = await Stage(fixture, key, ReplyFile(message));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), await response.Content.ReadAsStringAsync());
        Assert.That(fixture.Slack.Uploads, Is.Empty);
    }

    [Test, Parallelizable]
    [Description("An incoming file is served complete with its digest, and the token goes to Slack's file host alone.")]
    public async Task GetContent_HostedFile_ServesTheCompleteBytes() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        long message = await FileMessage(fixture);
        Serve(fixture, Content());

        HttpResponseMessage response = await Fetch(fixture, await Key(fixture), message);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
        Assert.That(await response.Content.ReadAsByteArrayAsync(), Is.EqualTo(Content()));
        Assert.That(response.Content.Headers.ContentType!.MediaType, Is.EqualTo("text/plain"));
        Assert.That(response.Content.Headers.ContentLength, Is.EqualTo(Content().Length));
        Assert.That(response.Content.Headers.ContentDisposition!.FileName, Is.EqualTo("report.txt"));
        Assert.That(response.Headers.GetValues("X-Content-SHA256").Single(), Is.EqualTo(Descriptor()["sha256"]));
        (Uri address, string authorization) = fixture.Slack.Requests.Single(request => request.Address.Host == "files.slack.com");
        Assert.That(new[] { address.AbsoluteUri, authorization }, Is.EqualTo(new[] { Private, Bearer() }));
    }

    [Test, Parallelizable]
    [Description("An address which is not Slack's file host over HTTPS gets no request and so no token.")]
    [TestCase("https://evil.example/files.slack.com/report.txt", false)]
    [TestCase("https://evilslack.com/report.txt", false)]
    [TestCase("https://evilfiles.slack.com/report.txt", false)]
    [TestCase("https://slack.com/report.txt", false)]
    [TestCase("https://other.slack.com/report.txt", false)]
    [TestCase("https://www.files.slack.com/report.txt", false)]
    [TestCase("https://files.slack.com./report.txt", false)]
    [TestCase("https://files.slack.com.evil.example/report.txt", false)]
    [TestCase("http://files.slack.com/report.txt", false)]
    [TestCase("https://files.slack.com:8443/report.txt", false)]
    [TestCase("https://somebody@files.slack.com/report.txt", false)]
    [TestCase("/report.txt", false)]
    [TestCase(Private, true)]
    public async Task GetContent_ExternalFileHost_SendsNoToken(string address, bool external) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        Dictionary<string, object> hosted = Hosted(Content().Length, address);
        hosted["is_external"] = external;
        long message = await FileMessage(fixture, hosted);
        Serve(fixture, Content());
        int before = fixture.Slack.Requests.Length;

        HttpResponseMessage response = await Fetch(fixture, await Key(fixture), message);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), await response.Content.ReadAsStringAsync());
        Assert.That((await Read(response))["code"], Is.EqualTo("file_not_hosted"));
        Assert.That(fixture.Slack.Requests.Skip(before).Select(request => request.Address.Host), Is.EqualTo(new[] { "slack.com" }));
    }

    [Test, Parallelizable]
    [Description("A redirect of the file host is not followed.")]
    public async Task GetContent_Redirect_IsNotFollowed() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        long message = await FileMessage(fixture);
        fixture.Slack.FileHost = _ => new HttpResponseMessage(HttpStatusCode.Redirect) {
            Headers = { Location = new Uri("https://evil.example/report.txt") }
        };

        HttpResponseMessage response = await Fetch(fixture, await Key(fixture), message);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadGateway), await response.Content.ReadAsStringAsync());
        Assert.That(fixture.Slack.Requests.Select(request => request.Address.Host), Has.Some.EqualTo("files.slack.com"));
        Assert.That(fixture.Slack.Requests.Select(request => request.Address.Host), Has.None.EqualTo("evil.example"));
    }

    [Test, Parallelizable]
    [Description("A body shorter or longer than Slack reported, such as a truncated file or an error page, is not served.")]
    [TestCase("the quarterly")]
    [TestCase("<html><body>Please sign in to your workspace</body></html>")]
    [TestCase("")]
    public async Task GetContent_LengthDiffersFromSlack_Returns409(string body) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        long message = await FileMessage(fixture);
        Serve(fixture, Encoding.UTF8.GetBytes(body));

        HttpResponseMessage response = await Fetch(fixture, await Key(fixture), message);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), await response.Content.ReadAsStringAsync());
        Assert.That((await Read(response))["code"], Is.EqualTo("file_length_mismatch"));
    }

    [Test, Parallelizable]
    [Description("A missing, deleted or oversized file, or a lookup Slack does not answer, serves no bytes.")]
    [TestCase("index", HttpStatusCode.NotFound, "file_not_found")]
    [TestCase("deleted", HttpStatusCode.NotFound, "file_not_found")]
    [TestCase("too-large", HttpStatusCode.RequestEntityTooLarge, "file_too_large")]
    [TestCase("refused", HttpStatusCode.BadGateway, "file_unavailable")]
    public async Task GetContent_FileNotAvailable_ServesNothing(string state, HttpStatusCode status, string code) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        long message = await FileMessage(fixture, state == "too-large" ? Hosted(62586881) : null);
        if (state == "deleted")
            fixture.Slack.Files.Clear();
        if (state == "refused")
            fixture.Slack.Fail("files.info", "missing_scope");

        HttpResponseMessage response = await Fetch(fixture, await Key(fixture), message, state == "index" ? 1 : 0);

        Assert.That(response.StatusCode, Is.EqualTo(status), await response.Content.ReadAsStringAsync());
        Assert.That((await Read(response))["code"], Is.EqualTo(code));
        Assert.That(fixture.Slack.Requests.Select(request => request.Address.Host), Has.None.EqualTo("files.slack.com"));
    }

    [Test, Parallelizable]
    [Description("Only the recipient fetches a file.")]
    public async Task GetContent_NotTheRecipient_Returns404() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        long message = await FileMessage(fixture);
        long stranger = await fixture.Database.AddUserAsync("read");
        int before = fixture.Slack.Requests.Length;

        HttpResponseMessage response = await Fetch(fixture,
            await fixture.Database.AddApiKeyAsync(stranger, SlackFixture.Pepper, "read"), message);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), await response.Content.ReadAsStringAsync());
        Assert.That(fixture.Slack.Requests, Has.Length.EqualTo(before));
    }

    [Test, Parallelizable]
    [Description("A message whose event holds no file has no attachments, and Slack is not asked for any.")]
    [TestCase("message")]
    [TestCase("app_mention")]
    public async Task GetActivity_MessageWithoutFiles_AsksSlackForNone(string type) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        string key = await Key(fixture);
        long message = await fixture.DeliverAsync(fixture.Message(type: type));

        HttpResponseMessage activity = await fixture.GetAsync(Rest.Path(TestSetup.BaseUrl, "api/messages", message, "slack", "activity"), key);
        HttpResponseMessage content = await Fetch(fixture, key, message);

        Assert.That(activity.StatusCode, Is.EqualTo(HttpStatusCode.OK), await activity.Content.ReadAsStringAsync());
        Assert.That((object[])(await Read(activity))["attachments"], Is.Empty);
        Assert.That(content.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), await content.Content.ReadAsStringAsync());
        Assert.That(fixture.Slack.Calls.Select(call => call.Method), Has.None.StartsWith("files."));
    }

    [Test, Parallelizable]
    [Description("An index keeps naming its file: one which is gone or cannot be looked up is never replaced by the next.")]
    [TestCase("deleted", HttpStatusCode.NotFound)]
    [TestCase("limited", HttpStatusCode.BadGateway)]
    public async Task GetContent_EarlierFileUnavailable_ServesNoOtherFile(string state, HttpStatusCode status) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        string key = await Key(fixture);
        Dictionary<string, object> received = fixture.Message(type: "app_mention");
        received["files"] = new object[] {
            new Dictionary<string, object> { ["id"] = "F7" }, new Dictionary<string, object> { ["id"] = "F8" }
        };
        long message = await fixture.DeliverAsync(received);
        fixture.Slack.Files["F8"] = Hosted(Content().Length);
        Serve(fixture, Content());
        if (state == "limited")
            fixture.Slack.Overrides["files.info"] = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests));

        HttpResponseMessage first = await Fetch(fixture, key, message);

        Assert.That(first.StatusCode, Is.EqualTo(status), await first.Content.ReadAsStringAsync());
        Assert.That(fixture.Slack.Calls.Single(call => call.Method == "files.info").Query, Is.EqualTo("file=F7"));
        Assert.That(fixture.Slack.Requests.Select(request => request.Address.Host), Has.None.EqualTo("files.slack.com"));
        fixture.Slack.Overrides.Clear();
        HttpResponseMessage second = await Fetch(fixture, key, message, 1);
        Assert.That(second.StatusCode, Is.EqualTo(HttpStatusCode.OK), await second.Content.ReadAsStringAsync());
        Assert.That(await second.Content.ReadAsByteArrayAsync(), Is.EqualTo(Content()));
    }

    [Test, Parallelizable]
    [Description("A body which breaks off while it is read is not served.")]
    public async Task GetContent_BodyBreaksOff_Returns409() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        long message = await FileMessage(fixture);
        fixture.Slack.FileHost = _ => new HttpResponseMessage(HttpStatusCode.OK) {
            Content = new StreamContent(new BrokenStream(Content()[..5]))
        };

        HttpResponseMessage response = await Fetch(fixture, await Key(fixture), message);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), await response.Content.ReadAsStringAsync());
        Assert.That((await Read(response))["code"], Is.EqualTo("file_length_mismatch"));
        Assert.That(fixture.Logs.Messages, Has.Some.Contains("event=slack.download.broken"));
    }

    [Test, Parallelizable]
    [Description("Under one UUID a file differing only in digest, size, type or name is another payload, before and after the send.")]
    public async Task PostReply_OtherFileUnderSameUuid_Returns409(
        [Values("digest", "size", "contentType", "name")] string difference, [Values(false, true)] bool sent) {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        string key = await Key(fixture);
        long message = await ChannelMessage(fixture);
        byte[] bytes = Content();
        Dictionary<string, object> other = Descriptor();
        switch (difference) {
            case "digest":
                bytes[0] = (byte)'T';
                other = Descriptor(bytes);
                break;
            case "size":
                other["size"] = bytes.Length + 1;
                break;
            case "contentType":
                other["contentType"] = "text/csv";
                break;
            default:
                other["name"] = "other.txt";
                break;
        }
        await Stage(fixture, key, ReplyFile(message));
        if (sent)
            Assert.That((await Reply(fixture, key, message)).StatusCode, Is.EqualTo(HttpStatusCode.OK));

        HttpResponseMessage replied = await Reply(fixture, key, message, descriptor: other);
        HttpResponseMessage staged = await Stage(fixture, key, ReplyFile(message), other, bytes);

        Assert.That(replied.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), await replied.Content.ReadAsStringAsync());
        Assert.That((await Read(replied))["code"], Is.EqualTo("reply_conflict"));
        Assert.That(staged.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), await staged.Content.ReadAsStringAsync());
        Assert.That((await Read(staged))["code"], Is.EqualTo(sent ? "file_claimed" : "reply_conflict"));
        Assert.That(fixture.Slack.Completions, Has.Length.EqualTo(sent ? 1 : 0));
        Assert.That(fixture.Slack.Uploads, Has.Length.EqualTo(1));
    }

    [Test, Parallelizable]
    [Description("A send which claims the UUID while the file goes up again keeps its upload.")]
    public async Task PutFile_SendClaimedDuringUpload_Returns409() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        string key = await Key(fixture);
        long message = await ChannelMessage(fixture);
        await Stage(fixture, key, ReplyFile(message));
        HttpStatusCode? sent = null;
        fixture.Slack.Overrides["file-host"] = async _ => {
            sent = (await Reply(fixture, key, message)).StatusCode;
            return new HttpResponseMessage(HttpStatusCode.OK);
        };

        HttpResponseMessage response = await Stage(fixture, key, ReplyFile(message));

        Assert.That(sent, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), await response.Content.ReadAsStringAsync());
        Assert.That((await Read(response))["code"], Is.EqualTo("file_claimed"));
        Assert.That((await fixture.DeliveriesAsync()).Single().FileId, Is.EqualTo("F1"));
    }

    [Test, Parallelizable]
    [Description("Of two first stagings of different files under one UUID the one saved first holds it.")]
    public async Task PutFile_OtherFileStagedDuringUpload_Returns409() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        string key = await Key(fixture);
        long message = await ChannelMessage(fixture);
        byte[] other = Encoding.UTF8.GetBytes("other");
        HttpStatusCode? winner = null;
        fixture.Slack.Overrides["file-host"] = async _ => {
            fixture.Slack.Overrides.Clear();
            winner = (await Stage(fixture, key, ReplyFile(message), Descriptor(other), other)).StatusCode;
            return new HttpResponseMessage(HttpStatusCode.OK);
        };

        HttpResponseMessage response = await Stage(fixture, key, ReplyFile(message));

        Assert.That(winner, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), await response.Content.ReadAsStringAsync());
        Assert.That((await Read(response))["code"], Is.EqualTo("reply_conflict"));
        SlackDelivery held = (await fixture.DeliveriesAsync()).Single();
        Assert.That(new[] { held.FileId, held.FileSha256 }, Is.EqualTo(new[] { "F2", (string)Descriptor(other)["sha256"] }));
    }

    [Test, Parallelizable]
    [Description("The right to answer which is lost while a reply file goes up leaves nothing staged.")]
    public async Task PutFile_MessageExpiredDuringUpload_Returns404() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        string key = await Key(fixture);
        long message = await ChannelMessage(fixture);
        fixture.Slack.Overrides["file-host"] = async _ => {
            await fixture.Database.Entities.Update<SlackInbound>().Set(row => row.ExpiresAt == 1L)
                .Where(row => row.MessageId == message).ExecuteAsync();
            return new HttpResponseMessage(HttpStatusCode.OK);
        };

        HttpResponseMessage response = await Stage(fixture, key, ReplyFile(message));

        Assert.That(fixture.Slack.Uploads, Has.Length.EqualTo(1));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), await response.Content.ReadAsStringAsync());
        Assert.That(await fixture.DeliveriesAsync(), Is.Empty);
    }
}
