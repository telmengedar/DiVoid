using System.Net;
using System.Text;
using Backend.tests.Fixtures;
using Pooshit.Http.Paths;
using Pooshit.Json;

namespace Backend.tests.Tests;

/// <summary>Block Kit messages to Slack, as replies and as free sends.</summary>
[TestFixture, Parallelizable]
public sealed class SlackBlockKitTests {
    const string SendId = "7c1a9e02-3b4d-4f6a-8e21-5d90ab4c7e13";

    static Task<string> Key(SlackFixture fixture) =>
        fixture.Database.AddApiKeyAsync(fixture.RecipientId, SlackFixture.Pepper, "read", "write");

    static Dictionary<string, object> Obj(params (string Key, object Value)[] fields) => fields.ToDictionary(field => field.Key, field => field.Value);

    static object[] List(params object[] items) => items;

    static Dictionary<string, object> Button(string label = "Approve") => Obj(("type", "actions"), ("elements", List(
        Obj(("type", "button"), ("action_id", "approve"), ("text", Obj(("type", "plain_text"), ("text", label)))))));

    static Dictionary<string, object> Rich(params object[] elements) => Obj(("type", "rich_text"), ("elements", List(
        Obj(("type", "rich_text_section"), ("elements", elements)))));

    static Dictionary<string, object> Card(string text = "please decide", params object[] blocks) =>
        Obj(("blocks", blocks.Length == 0 ? List(Button()) : blocks), ("text", text));

    static Dictionary<string, object> Reply(Dictionary<string, object> card, string? replyId = null, params string[] mentioned) {
        Dictionary<string, object> payload = Obj(("replyId", replyId ?? Guid.NewGuid().ToString("D")), ("format", "blockKit"), ("card", card));
        if (mentioned.Length > 0)
            payload["mentions"] = mentioned.Select((id, index) => (object)Obj(("id", id), ("name", index == 0 ? "Ada" : "Bo"))).ToArray();
        return payload;
    }

    static StringContent Content(Dictionary<string, object> fields) => new(Json.WriteString(fields), Encoding.UTF8, "application/json");

    static async Task<(SlackFixture Fixture, long MessageId, string Key)> Arrange(bool postgres = false) {
        SlackFixture fixture = await SlackFixture.CreateAsync(postgres);
        long messageId = await fixture.DeliverAsync(fixture.Message(type: "app_mention"));
        return (fixture, messageId, await Key(fixture));
    }

    static Task<HttpResponseMessage> Send(SlackFixture fixture, long messageId, string key, Dictionary<string, object> payload) =>
        fixture.SendAsync(HttpMethod.Post, Rest.Path(TestSetup.BaseUrl, "api/messages", messageId, "replies"), key, Content(payload));

    static Task<HttpResponseMessage> SendFree(SlackFixture fixture, string key, Dictionary<string, object> card, string conversationId = SlackFixture.Channel) =>
        fixture.SendAsync(HttpMethod.Post, Rest.Path(TestSetup.BaseUrl, "api/slack/messages"), key, Content(Obj(
            ("sendId", SendId), ("target", Obj(("conversationId", conversationId))), ("format", "blockKit"), ("card", card))));

    static async Task<Dictionary<string, object>> Read(HttpResponseMessage response) =>
        Json.Read<Dictionary<string, object>>(await response.Content.ReadAsStringAsync());

    [Test, Parallelizable]
    [Description("A null entry of a block is not forwarded to Slack.")]
    public async Task PostAsync_BlockWithNullEntry_PostsWithoutIt() {
        (SlackFixture fixture, long messageId, string key) = await Arrange();
        using SlackFixture owned = fixture;
        Dictionary<string, object> section = Obj(("type", "section"), ("accessory", null!),
            ("text", Obj(("type", "mrkdwn"), ("text", "ready"), ("verbatim", null!))));

        HttpResponseMessage response = await Send(fixture, messageId, key, Reply(Card("ready", section)));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
        Assert.That(fixture.Slack.Posts.Single(), Does.Contain("\"section\"").And.Not.Contain("null"));
    }

    [Test, Parallelizable]
    [Description("The blocks and the fallback text are posted with tags rendered and declared users notified.")]
    public async Task PostReply_BlockKit_PostsBlocksAndText() {
        (SlackFixture fixture, long messageId, string key) = await Arrange();
        using SlackFixture owned = fixture;
        object[] blocks = List(
            Obj(("type", "section"), ("text", Obj(("type", "mrkdwn"), ("text", "<at>Ada</at> see <!date^1700000000^{date}|today>")))),
            Obj(("type", "markdown"), ("text", "for <at>Ada</at>")),
            Rich(Obj(("type", "text"), ("text", "and "), ("style", Obj(("bold", true)))), Obj(("type", "user"), ("user_id", "U0BO")),
                Obj(("type", "link"), ("url", "https://docs.invalid/")), Obj(("type", "emoji"), ("name", "wave")),
                Obj(("type", "color"), ("value", "#ffffff")), Obj(("type", "date"), ("timestamp", 1700000000)),
                Obj(("type", "channel"), ("channel_id", "C0OTHER"))),
            Button());

        HttpResponseMessage response = await Send(fixture, messageId, key,
            Reply(Card("<at>Ada</at>, please decide", blocks), mentioned: ["U0ADA", "U0BO"]));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
        string posted = fixture.Slack.Posts.Single();
        Assert.That(posted, Does.Not.Contain("<at>"));
        Dictionary<string, object> request = Json.Read<Dictionary<string, object>>(posted);
        Assert.That(request["text"], Is.EqualTo("<@U0ADA>, please decide"));
        object[] sent = (object[])request["blocks"];
        Assert.That(sent, Has.Length.EqualTo(4));
        Assert.That(((Dictionary<string, object>)((Dictionary<string, object>)sent[0])["text"])["text"],
            Is.EqualTo("<@U0ADA> see <!date^1700000000^{date}|today>"));
        Assert.That(((Dictionary<string, object>)sent[1])["text"], Is.EqualTo("for <@U0ADA>"));
        Assert.That(Json.WriteString(sent[2]), Is.EqualTo(Json.WriteString(blocks[2])));
        Assert.That(Json.WriteString(sent[3]), Is.EqualTo(Json.WriteString(blocks[3])));
        Assert.That(request["channel"], Is.EqualTo(SlackFixture.Channel));
        Assert.That(request.ContainsKey("thread_ts"), Is.True);
    }

    static Dictionary<string, object> TableWithBroadcastInList() {
        Dictionary<string, object> section = Obj(("type", "rich_text_section"), ("elements", List(Obj(("type", "broadcast"), ("range", "here")))));
        Dictionary<string, object> list = Obj(("type", "rich_text_list"), ("elements", List(section)));
        Dictionary<string, object> cell = Obj(("type", "rich_text"), ("elements", List(list)));
        return Obj(("type", "table"), ("rows", List(List(cell))));
    }

    static Dictionary<string, object> Container(string type) => Obj(("type", "rich_text"), ("elements", List(
        Obj(("type", type), ("elements", List(Obj(("type", "broadcast"), ("range", "channel"))))))));

    static IEnumerable<TestCaseData> NotifyingElements() {
        yield return new TestCaseData(Card(blocks: [Rich(Obj(("type", "broadcast"), ("range", "channel")))]), "broadcast").SetName("broadcast");
        yield return new TestCaseData(Card(blocks: [Rich(Obj(("type", "usergroup"), ("usergroup_id", "S1")))]), "usergroup").SetName("usergroup");
        yield return new TestCaseData(Card(blocks: [Rich(Obj(("type", "user"), ("user_id", "U0OTHER")))]), "U0OTHER").SetName("undeclared-user");
        yield return new TestCaseData(Card(blocks: [Rich(Obj(("type", "team"), ("team_id", "T1")))]), "team").SetName("unknown-element");
        yield return new TestCaseData(Card(blocks: [TableWithBroadcastInList()]), "broadcast").SetName("nested-in-table-list");
        yield return new TestCaseData(Card(blocks: [Rich(Obj(("range", "channel")))]), "untyped").SetName("element-without-type");
        yield return new TestCaseData(Card(blocks: [Rich(Obj(("type", 5), ("range", "channel")))]), "untyped").SetName("element-with-numeric-type");
        yield return new TestCaseData(Card(blocks: [Rich(Obj(("type", "user")))]), "user").SetName("user-without-id");
        yield return new TestCaseData(Card(blocks: [Rich(Obj(("type", new string('t', 39) + "\U0001F600tail")))]), new string('t', 39))
            .SetName("element-type-cut-inside-surrogate-pair");
        yield return new TestCaseData(Card(blocks: [Rich(Obj(("type", new string('t', 38) + "\U0001F600tail")))]), new string('t', 38) + "\U0001F600")
            .SetName("element-type-cut-behind-surrogate-pair");
        yield return new TestCaseData(Card(blocks: [Rich(Obj(("type", "broadcast"), ("range", "channel"), ("unsafe", true)))]), "broadcast")
            .SetName("element-with-a-flag");
        yield return new TestCaseData(Card(blocks: [Container("rich_text_quote")]), "broadcast").SetName("broadcast-in-quote");
        yield return new TestCaseData(Card(blocks: [Container("rich_text_preformatted")]), "broadcast").SetName("broadcast-in-preformatted");
        yield return new TestCaseData(Card(blocks: [Obj(("type", "section"), ("text", Obj(("type", "mrkdwn"), ("text", "<!channel> look"))))]),
            "<!channel>").SetName("broadcast-notation");
        yield return new TestCaseData(Card(blocks: [Button("@here")]), "@here").SetName("broadcast-word-on-button");
        yield return new TestCaseData(Card("<!subteam^S1> look"), "<!subteam^S1>").SetName("group-in-fallback");
        yield return new TestCaseData(Card("<@U0OTHER> look"), "<@U0OTHER>").SetName("undeclared-in-fallback");
    }

    [Test, Parallelizable]
    [TestCaseSource(nameof(NotifyingElements))]
    [Description("No block and no fallback text can notify a channel, a group or a person who was not declared.")]
    public async Task PostReply_BlockKitNotifyingElement_IsRejected(Dictionary<string, object> card, string refused) {
        (SlackFixture fixture, long messageId, string key) = await Arrange();
        using SlackFixture owned = fixture;
        HttpResponseMessage harmless = await Send(fixture, messageId, key, Reply(Card(), mentioned: "U0ADA"));
        Assert.That(harmless.StatusCode, Is.EqualTo(HttpStatusCode.OK), await harmless.Content.ReadAsStringAsync());

        HttpResponseMessage response = await Send(fixture, messageId, key, Reply(card, mentioned: "U0ADA"));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Dictionary<string, object> error = await Read(response);
        Assert.That(new[] { error["code"], error["refusedText"] }, Is.EqualTo(new object[] { "mention-mismatch", refused }));
        Assert.That(fixture.Slack.Posts, Has.Length.EqualTo(1));
    }

    [Test, Parallelizable]
    [Description("The card takes exactly blocks and a text, without a body, and tags only where Slack reads mention notation.")]
    [TestCase("body-with-card", "invalid-body")]
    [TestCase("no-card", "invalid-body")]
    [TestCase("no-text", "invalid-body")]
    [TestCase("blank-text", "invalid-body")]
    [TestCase("empty-blocks", "invalid-body")]
    [TestCase("other-key", "invalid-body")]
    [TestCase("markdown-with-card", "invalid-body")]
    [TestCase("adaptive-card", "invalid-body")]
    [TestCase("tag-in-plain-text", "mention-mismatch")]
    [TestCase("tag-without-mention", "mention-mismatch")]
    public async Task PostReply_BlockKitShape_IsRejected(string fault, string code) {
        (SlackFixture fixture, long messageId, string key) = await Arrange();
        using SlackFixture owned = fixture;
        Dictionary<string, object> card = Card();
        Dictionary<string, object> payload = Reply(card, mentioned: "U0ADA");
        switch (fault) {
            case "body-with-card":
                payload["body"] = "text";
                break;
            case "no-card":
                payload.Remove("card");
                break;
            case "no-text":
                card.Remove("text");
                break;
            case "blank-text":
                card["text"] = " ";
                break;
            case "empty-blocks":
                card["blocks"] = List();
                break;
            case "other-key":
                card["channel"] = "C0OTHER";
                break;
            case "markdown-with-card":
                payload["format"] = "markdown";
                payload["body"] = "text";
                break;
            case "adaptive-card":
                payload["format"] = "adaptiveCard";
                payload["card"] = Obj(("type", "AdaptiveCard"), ("version", "1.5"));
                break;
            case "tag-in-plain-text":
                card["blocks"] = List(Button("<at>Ada</at>"));
                break;
            case "tag-without-mention":
                card["text"] = "<at>Nobody</at>";
                break;
        }

        HttpResponseMessage response = await Send(fixture, messageId, key, payload);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That((await Read(response))["code"], Is.EqualTo(code));
        Assert.That(fixture.Slack.Posts, Is.Empty);
    }

    [Test, Parallelizable]
    [Description("The same reply UUID and card send nothing again, whatever the order of the fields, and a changed card is refused.")]
    public async Task PostReply_BlockKitRepeatedId_SendsOnceAndRefusesAChange([Values(false, true)] bool postgres) {
        (SlackFixture fixture, long messageId, string key) = await Arrange(postgres);
        using SlackFixture owned = fixture;
        const string id = "3f2b8c54-6a1e-4d9b-9c3f-0a7d5e1b2c4d";

        HttpResponseMessage first = await Send(fixture, messageId, key, Reply(Card(), id));
        HttpResponseMessage reordered = await Send(fixture, messageId, key,
            Reply(Obj(("text", "please decide"), ("blocks", List(Button()))), id));
        HttpResponseMessage otherBlocks = await Send(fixture, messageId, key, Reply(Card(blocks: [Button("Reject")]), id));
        HttpResponseMessage otherText = await Send(fixture, messageId, key, Reply(Card("decide now"), id));

        Assert.That(first.StatusCode, Is.EqualTo(HttpStatusCode.OK), await first.Content.ReadAsStringAsync());
        Assert.That(await Read(reordered), Is.EqualTo(await Read(first)));
        Assert.That(new[] { otherBlocks.StatusCode, otherText.StatusCode }, Is.All.EqualTo(HttpStatusCode.Conflict));
        Assert.That((await Read(otherBlocks))["code"], Is.EqualTo("reply_conflict"));
        Assert.That(fixture.Slack.Posts, Has.Length.EqualTo(1));
    }

    [Test, Parallelizable]
    [Description("A Block Kit send Slack did not confirm is unknown and is not sent again.")]
    public async Task PostReply_BlockKitUnconfirmed_ReportsUnknownAndRefusesResend() {
        (SlackFixture fixture, long messageId, string key) = await Arrange();
        using SlackFixture owned = fixture;
        const string id = "3f2b8c54-6a1e-4d9b-9c3f-0a7d5e1b2c4d";
        fixture.Slack.Fail("chat.postMessage", "fatal_error");

        HttpResponseMessage failed = await Send(fixture, messageId, key, Reply(Card(), id));
        fixture.Slack.Overrides.Clear();
        HttpResponseMessage resent = await Send(fixture, messageId, key, Reply(Card(), id));

        Assert.That((await Read(failed))["code"], Is.EqualTo("reply_outcome_unknown"));
        Assert.That(resent.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        Assert.That(fixture.Slack.Posts, Has.Length.EqualTo(1));
    }

    [Test, Parallelizable]
    [Description("A free Block Kit send Slack did not confirm is unknown and is not sent again.")]
    public async Task PostMessage_BlockKitUnconfirmed_ReportsUnknownAndSendsNothingAgain() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        string key = await Key(fixture);
        fixture.Slack.Fail("chat.postMessage", "fatal_error");

        HttpResponseMessage failed = await SendFree(fixture, key, Card());
        fixture.Slack.Overrides.Clear();
        HttpResponseMessage resent = await SendFree(fixture, key, Card());

        Assert.That((await Read(failed))["code"], Is.EqualTo("send_outcome_unknown"));
        Assert.That(resent.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        Assert.That(fixture.Slack.Posts, Has.Length.EqualTo(1));
    }

    [Test, Parallelizable]
    [Description("A free send posts the card outside any thread, once per send UUID, and refuses another card or destination under it.")]
    public async Task PostMessage_BlockKit_PostsOnceAndRefusesAChange() {
        using SlackFixture fixture = await SlackFixture.CreateAsync();
        string key = await Key(fixture);

        HttpResponseMessage first = await SendFree(fixture, key, Card());
        HttpResponseMessage repeated = await SendFree(fixture, key, Card());
        HttpResponseMessage otherCard = await SendFree(fixture, key, Card(blocks: [Button("Reject")]));
        HttpResponseMessage otherTarget = await SendFree(fixture, key, Card(), "C0OTHER");

        Assert.That(first.StatusCode, Is.EqualTo(HttpStatusCode.OK), await first.Content.ReadAsStringAsync());
        Assert.That(await Read(repeated), Is.EqualTo(await Read(first)));
        Assert.That(new[] { otherCard.StatusCode, otherTarget.StatusCode }, Is.All.EqualTo(HttpStatusCode.Conflict));
        Assert.That((await Read(otherCard))["code"], Is.EqualTo("send_conflict"));
        Dictionary<string, object> posted = Json.Read<Dictionary<string, object>>(fixture.Slack.Posts.Single());
        Assert.That(new[] { posted["channel"], posted["text"] }, Is.EqualTo(new object[] { SlackFixture.Channel, "please decide" }));
        Assert.That(((object[])posted["blocks"]).Single(), Is.InstanceOf<Dictionary<string, object>>());
        Assert.That(posted.ContainsKey("thread_ts"), Is.False);
    }

    static StringContent Raw(string idField, string block) => new(
        $$$"""{{{{idField}}},"format":"blockKit","card":{"text":"t","blocks":[{{{block}}}]}}""", Encoding.UTF8, "application/json");

    static Task<HttpResponseMessage> SendRaw(SlackFixture fixture, long messageId, string key, bool free, string block) =>
        free
            ? fixture.SendAsync(HttpMethod.Post, Rest.Path(TestSetup.BaseUrl, "api/slack/messages"), key,
                Raw($$"""
                    "sendId":"{{Guid.NewGuid():D}}","target":{"conversationId":"{{SlackFixture.Channel}}"}
                    """, block))
            : fixture.SendAsync(HttpMethod.Post, Rest.Path(TestSetup.BaseUrl, "api/messages", messageId, "replies"), key,
                Raw($$"""
                    "replyId":"{{Guid.NewGuid():D}}"
                    """, block));

    static IEnumerable<TestCaseData> CraftedNames() {
        (string Name, string Block)[] cases = [
            ("broadcast-element",
                """{"type":"divider","block_id\":\"a\"},{\"type\":\"rich_text\",\"elements\":[{\"type\":\"rich_text_section\",\"elements\":[{\"type\":\"broadcast\",\"range\":\"channel\"}]}],\"block_id":"b"}"""),
            ("undeclared-user",
                """{"type":"divider","block_id\":\"a\"},{\"type\":\"rich_text\",\"elements\":[{\"type\":\"rich_text_section\",\"elements\":[{\"type\":\"user\",\"user_id\":\"U0OTHER\"}]}],\"block_id":"b"}"""),
            ("user-group",
                """{"type":"divider","block_id\":\"a\"},{\"type\":\"rich_text\",\"elements\":[{\"type\":\"rich_text_section\",\"elements\":[{\"type\":\"usergroup\",\"usergroup_id\":\"S1\"}]}],\"block_id":"b"}"""),
            ("notation-in-mrkdwn",
                """{"type":"divider","block_id\":\"a\"},{\"type\":\"section\",\"text\":{\"type\":\"mrkdwn\",\"text\":\"<!channel>\"},\"block_id":"b"}"""),
            ("top-level-fields",
                """{"type":"divider","block_id\":\"a\"}],\"link_names\":true,\"reply_broadcast\":true,\"channel\":\"C0VICTIM\",\"attachments\":[{\"fallback":"b"}"""),
            ("in-nested-object",
                """{"type":"section","text":{"type":"plain_text","text":"x","a\":\"b\"}},{\"type\":\"rich_text\",\"elements\":[{\"type\":\"rich_text_section\",\"elements\":[{\"type\":\"broadcast\",\"range\":\"channel\"}]}],\"c\":{\"d":"e"}}"""),
            ("in-rich-text-element",
                """{"type":"rich_text","elements":[{"type":"rich_text_section","elements":[{"type":"text","text":"x","a\":\"b\"},{\"type\":\"broadcast\",\"range\":\"channel\",\"c":"d"}]}]}"""),
            ("backslash-only", """{"type":"divider","a\\b":"c"}"""),
            ("control-character-only", """{"type":"divider","a\nb":"c"}""")
        ];
        foreach ((string name, string block) in cases) {
            yield return new TestCaseData(false, block).SetName("reply-" + name);
            yield return new TestCaseData(true, block).SetName("free-send-" + name);
        }
    }

    [Test, Parallelizable]
    [TestCaseSource(nameof(CraftedNames))]
    [Description("A field name which would turn into structure when written posts nothing, as reply and as free send.")]
    public async Task Render_CraftedFieldName_IsRejected(bool free, string block) {
        (SlackFixture fixture, long messageId, string key) = await Arrange();
        using SlackFixture owned = fixture;
        HttpResponseMessage harmless = await SendRaw(fixture, messageId, key, free, """{"type":"divider","block_id":"a"}""");
        Assert.That(harmless.StatusCode, Is.EqualTo(HttpStatusCode.OK), await harmless.Content.ReadAsStringAsync());

        HttpResponseMessage response = await SendRaw(fixture, messageId, key, free, block);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Dictionary<string, object> error = await Read(response);
        Assert.That(error["code"], Is.EqualTo("invalid-body"));
        Assert.That(error["text"], Does.Contain("field name"));
        Assert.That(fixture.Slack.Posts, Has.Length.EqualTo(1));
    }

    [Test, Parallelizable]
    [Description("Identifiers which Slack returns as field names of a click take no character which would break that name.")]
    public async Task Render_UnwritableIdentifier_IsRejected([Values(false, true)] bool free, [Values("block_id", "action_id")] string field,
        [Values("a\"b", "a\\b", "a\nb")] string id) {
        (SlackFixture fixture, long messageId, string key) = await Arrange();
        using SlackFixture owned = fixture;
        HttpResponseMessage harmless = await SendRaw(fixture, messageId, key, free,
            Json.WriteString(Obj(("type", "divider"), (field, "approve:item-1/ä b"))));
        Assert.That(harmless.StatusCode, Is.EqualTo(HttpStatusCode.OK), await harmless.Content.ReadAsStringAsync());

        HttpResponseMessage response = await SendRaw(fixture, messageId, key, free, Json.WriteString(Obj(("type", "divider"), (field, id))));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That((await Read(response))["text"], Does.Contain("block_id and action_id"));
        Assert.That(fixture.Slack.Posts, Has.Length.EqualTo(1));
    }

    [Test, Parallelizable]
    [Description("Text which is not valid Unicode is refused rather than posted changed.")]
    public async Task Render_LoneSurrogate_IsRejected([Values(false, true)] bool free,
        [Values("""{"type":"section","text":{"type":"plain_text","text":"a\ud800b"}}""",
            """{"type":"section","text":{"type":"mrkdwn","text":"a\udc00b"}}""")] string block) {
        (SlackFixture fixture, long messageId, string key) = await Arrange();
        using SlackFixture owned = fixture;
        HttpResponseMessage harmless = await SendRaw(fixture, messageId, key, free, """{"type":"divider"}""");
        Assert.That(harmless.StatusCode, Is.EqualTo(HttpStatusCode.OK), await harmless.Content.ReadAsStringAsync());

        HttpResponseMessage response = await SendRaw(fixture, messageId, key, free, block);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(fixture.Slack.Posts, Has.Length.EqualTo(1));
    }

    [Test, Parallelizable]
    [Description("A fallback text which is not valid Unicode is refused rather than posted changed.")]
    public async Task Render_LoneSurrogateInFallback_IsRejected() {
        (SlackFixture fixture, long messageId, string key) = await Arrange();
        using SlackFixture owned = fixture;

        HttpResponseMessage response = await fixture.SendAsync(HttpMethod.Post,
            Rest.Path(TestSetup.BaseUrl, "api/messages", messageId, "replies"), key, new StringContent(
                $$$"""{"replyId":"{{{Guid.NewGuid():D}}}","format":"blockKit","card":{"text":"a\ud800b","blocks":[{"type":"divider"}]}}""",
                Encoding.UTF8, "application/json"));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(fixture.Slack.Posts, Is.Empty);
    }
}
