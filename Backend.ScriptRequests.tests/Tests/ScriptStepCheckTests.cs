using Backend.Models.ScriptRequests;
using Backend.Services.ScriptRequests;
using Backend.tests.Fixtures;
using static Backend.tests.Fixtures.ApiAccesses;

namespace Backend.tests.Tests;

/// <summary>What a free change may ask for, and what of it is frozen.</summary>
[TestFixture, Parallelizable]
public sealed class ScriptStepCheckTests {
    static ScriptStep[] Freeze(params ScriptStepParameters[] steps) {
        using ApiStandIn api = new(tls: false);
        return ScriptStepCheck.Freeze(steps, For(api));
    }

    static string Refused(params ScriptStepParameters[] steps) => Assert.Throws<ArgumentException>(() => Freeze(steps))!.Message;

    static ScriptStep[] FreezeWithWideLines(params ScriptStepParameters[] steps) {
        using ApiStandIn api = new(tls: false);
        ScriptAccess access = For(api);
        access.Paths = [
            .. access.Paths,
            new() { Method = "GET", Path = "/v1/*/*" },
            new() { Method = "POST", Path = "/v1/*" },
            new() { Method = "POST", Path = "/v1/*/*" },
            new() { Method = "PATCH", Path = "/v1/*/*" },
            new() { Method = "PUT", Path = "/v1/*/*" },
            new() { Method = "PUT", Path = "/v1/*/*/*", ChangeField = true },
            new() { Method = "GET", Path = "/v1/*/*/*" },
            new() { Method = "PUT", Path = "/v1/accounts/*/*", Require = ["reason"] }
        ];
        return ScriptStepCheck.Freeze(steps, access);
    }

    static string RefusedWithWideLines(params ScriptStepParameters[] steps) =>
        Assert.Throws<ArgumentException>(() => FreezeWithWideLines(steps))!.Message;

    static ScriptCondition Condition(string method, string path, string body, ScriptConditionParameters condition) =>
        Freeze(Call(method, path, body, condition)).Single().Conditions.Single();

    [TestCase("//localhost:1/v1/items/1"), Parallelizable, Category("Unit")]
    [TestCase("https://localhost:1/v1/items/1")]
    [TestCase("\\\\localhost\\v1\\items\\1")]
    [TestCase("v1/items/1")]
    [TestCase("/v1/users/1")]
    [TestCase("/v1/Items/1")]
    [TestCase("/v1/items/1/secrets")]
    [TestCase("/v1/items/..")]
    [TestCase("/v1/items/%31")]
    [TestCase("/v1/items/1#x")]
    [TestCase("/v1/items/1 ")]
    [TestCase("/v1/items/1\n")]
    [TestCase("/v1/tickets")]
    [TestCase(null)]
    public void Freeze_ConditionReadingAnUnlistedOrDifferentlyFormedAddress_IsRefused(string? read) =>
        Assert.That(() => Freeze(Call("POST", "/v1/items", null, When(read!, "empty", null, "a"))),
            Throws.ArgumentException.With.Message.Contains("allowed"));

    [TestCase("/v1/items/1\n"), Parallelizable, Category("Unit")]
    [TestCase("/v1/items/1?a=1\n")]
    public void Freeze_AddressEndingInALineBreak_IsRefused(string path) =>
        Assert.That(Refused(Call("POST", path)), Does.Contain("no allowed address"));

    [TestCase("add"), Parallelizable, Category("Unit")]
    [TestCase("remove")]
    [TestCase("flag")]
    [TestCase("test")]
    public void Freeze_PatchOtherThanReplace_IsRefusedOnARestrictedLine(string op) =>
        Assert.That(Refused(Call("PATCH", "/v1/accounts/5", $"[{{\"op\":\"{op}\",\"path\":\"/monthlybudget\",\"value\":1}}]",
            When("/v1/accounts/5", "value", "1", "monthlyBudget"))), Does.Contain("which replaces"));

    [TestCase("add", false), Parallelizable, Category("Unit")]
    [TestCase("remove", false)]
    [TestCase("Replace", true)]
    public void Freeze_OldValueOfAPatch_IsOnlyOfWhatIsReplaced(string op, bool oldValue) =>
        Assert.That(Condition("PATCH", "/v1/items/1", $"[{{\"op\":\"{op}\",\"path\":\"/a\",\"value\":1}}]",
            When("/v1/items/1", "value", "1", "a")).OldValue, Is.EqualTo(oldValue));

    const string Budget = "{\"op\":\"replace\",\"path\":\"/monthlybudget\",\"value\":1}";
    const string Refill = "{\"op\":\"replace\",\"path\":\"/autorefill\",\"value\":true}";

    [Test, Parallelizable, Category("Unit")]
    public void Freeze_SamePatchTargetTwice_IsRefused() =>
        Assert.That(Refused(Call("PATCH", "/v1/accounts/5", $"[{Budget},{Budget.Replace("budget", "Budget")}]",
            When("/v1/accounts/5", "value", "1", "monthlyBudget"))), Does.Contain("each once"));

    [Test, Parallelizable, Category("Unit")]
    public void Freeze_WalletPatchWithoutAnOldValueForEachPath_IsRefused() {
        ScriptConditionParameters budget = When("/v1/accounts/5", "value", "1", "monthlyBudget");
        ScriptConditionParameters refill = When("/v1/accounts/5", "value", "false", "autoRefill");
        string both = $"[{Budget},{Refill}]";

        Assert.That(Refused(Call("PATCH", "/v1/accounts/5", both)), Does.Contain("old value of /monthlybudget"));
        Assert.That(Refused(Call("PATCH", "/v1/accounts/5", both, budget)), Does.Contain("old value of /autorefill"));
        Assert.That(Refused(Call("PATCH", "/v1/accounts/5", both, refill)), Does.Contain("old value of /monthlybudget"));
        Assert.That(Freeze(Call("PATCH", "/v1/accounts/5", both, budget, refill)).Single().Conditions, Has.Length.EqualTo(2));
    }

    [TestCase("/v1/accounts/6", "value", "monthlyBudget"), Parallelizable, Category("Unit")]
    [TestCase("/v1/accounts/5?x=1", "value", "monthlyBudget")]
    [TestCase("/v1/accounts/5", "value", "cap")]
    [TestCase("/v1/accounts/5", "count", "monthlyBudget")]
    public void Freeze_WalletPatchWithAnotherCondition_IsRefused(string read, string expect, string field) =>
        Assert.That(Refused(Call("PATCH", "/v1/accounts/5", $"[{Budget}]", When(read, expect, "1", field))),
            Does.Contain("old value of /monthlybudget"));

    [Test, Parallelizable, Category("Unit")]
    public void Freeze_LimitsOfALaterMatchingLine_Apply() {
        using ApiStandIn api = new(tls: false);
        ScriptAccess access = For(api);
        access.Paths = [.. access.Paths, new() { Method = "POST", Path = "/v1/items", Require = ["key"] }];

        Assert.That(() => ScriptStepCheck.Freeze([Call("POST", "/v1/items", "{}")], access),
            Throws.ArgumentException.With.Message.Contains("needs 'key'"));
        Assert.That(ScriptStepCheck.Freeze([Call("POST", "/v1/items", "{\"key\":1}")], access), Has.Length.EqualTo(1));
    }

    [TestCase("\"\\ud800\""), Parallelizable, Category("Unit")]
    [TestCase("{\"\\udc00\":1}")]
    [TestCase("{\"a\":[\"x\\ud800y\"]}")]
    public void Freeze_HalfASurrogatePair_IsRefused(string text) {
        Assert.That(Refused(Call("POST", "/v1/items", text)), Does.Contain("surrogate"));
        Assert.That(Refused(Change("/v1/specs/1", null, text, "a")), Does.Contain("surrogate"));
        Assert.That(Refused(Change("/v1/specs/1", text, "1", "a")), Does.Contain("surrogate"));
        Assert.That(Refused(Call("POST", "/v1/items", null, When("/v1/items/1", "value", text, "a"))), Does.Contain("surrogate"));
    }

    [TestCase("/v1/items/1?a=1#&dryRun=true"), Parallelizable, Category("Unit")]
    [TestCase("/v1/items/1?a=b c")]
    [TestCase("/v1/items/1?a=%23")]
    [TestCase("/v1/items/1?a=\u00fc")]
    [TestCase("/v1/items/1?a={1}")]
    [TestCase("/v1/items/1#x")]
    public void Freeze_AddressWithFragmentIsRefused_AlsoSpaceAndPercent(string path) =>
        Assert.That(Refused(Call("POST", path)), Does.Contain("no allowed address"));

    [Test, Parallelizable, Category("Unit")]
    public void Freeze_QueryOfAllowedCharacters_IsKept() {
        const string path = "/v1/items/1?b=x-_.~!$&'()*+,;=:@/?[]";

        Assert.That(Freeze(Call("POST", path)).Single().Path, Is.EqualTo(path));
    }

    [TestCase("/v1/items/../tickets"), Parallelizable, Category("Unit")]
    [TestCase("/v1/items/.")]
    [TestCase("/v1//items/1")]
    [TestCase("//other.example/v1/items/1")]
    [TestCase("https://other.example/v1/items/1")]
    [TestCase("v1/items/1")]
    [TestCase("/v1/items/%2e%2e")]
    [TestCase("/v1/items/1/")]
    [TestCase("/v1/users/1")]
    [TestCase(null)]
    public void Freeze_PathOutsideTheListOrWithOtherSpelling_IsRefused(string? path) =>
        Assert.That(() => Freeze(Call("POST", path!)), Throws.ArgumentException);

    [Test, Parallelizable, Category("Unit")]
    public void Freeze_MethodNotInTheListIsRefused_ForAListedPath() {
        Assert.That(Freeze(Call("POST", "/v1/items")), Has.Length.EqualTo(1));
        Assert.That(Refused(Call("DELETE", "/v1/items")), Does.Contain("not allowed by the access"));
        Assert.That(Refused(Call("post", "/v1/items")), Does.Contain("The method of a call"));
        Assert.That(Refused(Call("GET", "/v1/items")), Does.Contain("The method of a call"));
    }

    [Test, Parallelizable, Category("Unit")]
    public void Freeze_StarDoesNotMatchTwoSegments_IsRefused() =>
        Assert.That(Refused(Call("POST", "/v1/items/1/secrets")), Does.Contain("not allowed by the access"));

    [Test, Parallelizable, Category("Unit")]
    public void Freeze_SchedulerIsNotReachableThroughTickets_IsRefused() =>
        Assert.That(Refused(Call("POST", "/v1/tickets/scheduler", "{\"topic\":\"feed.import\"}")), Does.Contain("not allowed by the access"));

    [TestCase("POST", "/v1/Items"), Parallelizable, Category("Unit")]
    [TestCase("POST", "/v1/Tickets")]
    [TestCase("POST", "/V1/items")]
    public void Freeze_PathInOtherCaseIsRefused_Always(string method, string path) =>
        Assert.That(Refused(Call(method, path)), Does.Contain("not allowed by the access"));

    [TestCase("POST", "/v1/Accounts/Transactions", "{}", "needs 'bookingKey'"), Parallelizable, Category("Unit")]
    [TestCase("POST", "/v1/ACCOUNTS/TRANSACTIONS", "{\"bookingKey\":\"k\",\"amount\":-10}", "needs 'exact': true")]
    [TestCase("POST", "/v1/Tickets", "{\"topic\":\"mail.send\"}", "'topic' has to be one of")]
    [TestCase("PATCH", "/v1/Accounts/5", "{\"amount\":5}", "which replaces")]
    [TestCase("PATCH", "/v1/Accounts/5", "[{\"op\":\"replace\",\"path\":\"/monthlybudget\",\"value\":1}]", "old value of /monthlybudget")]
    [TestCase("PUT", "/v1/Specs/1", "{}", "only allowed as changing one field")]
    public void Freeze_OtherCasedPathAllowedByAWideLine_IsRefusedByTheLimitOfTheLiteralLine(string method, string path, string body,
        string refusal) {
        Assert.That(FreezeWithWideLines(Call(method, "/v1/Other/1", body)), Has.Length.EqualTo(1));
        Assert.That(RefusedWithWideLines(Call(method, path, body)), Does.Contain(refusal));
    }

    [Test, Parallelizable, Category("Unit")]
    public void Freeze_OtherCasedPathAllowedByAWideLine_HasTheNoteAndMarkOfTheLiteralLine() {
        ScriptStep[] steps = FreezeWithWideLines(Call("POST", "/v1/Accounts/Transactions", "{\"bookingKey\":\"k\"}"),
            Call("PATCH", "/v1/Items/1", "{}"));

        Assert.That(steps[0].Notes, Is.EqualTo(new[] { "Books money" }));
        Assert.That(steps[1].KeepsWorking, Is.True);
    }

    [Test, Parallelizable, Category("Unit")]
    public void Freeze_ChangeOfAnotherCasedPathWithABodyLimit_IsRefused() {
        Assert.That(FreezeWithWideLines(Change("/v1/Other/1/2", "1", "2", "a")), Has.Length.EqualTo(1));
        Assert.That(RefusedWithWideLines(Change("/v1/Accounts/1/2", "1", "2", "a")), Does.Contain("not allowed on"));
    }

    [TestCase("{\"topic\":\"mail.send\"}"), Parallelizable, Category("Unit")]
    [TestCase("{\"topic\":\"Feed.Import\"}")]
    [TestCase("{\"other\":\"feed.import\"}")]
    [TestCase("{\"topic\":[\"feed.import\"]}")]
    [TestCase("[\"feed.import\"]")]
    [TestCase(null)]
    public void Freeze_TopicOutsideTheListIsRefused_AlsoMissingOrOtherCase(string? body) =>
        Assert.That(Refused(Call("POST", "/v1/tickets", body)), Does.Contain("'topic' has to be one of"));

    [Test, Parallelizable, Category("Unit")]
    public void Freeze_ListedTopic_IsTheTitle() =>
        Assert.That(Freeze(Call("POST", "/v1/tickets", "{\"Topic\":\"feed.import\"}")).Single().Title, Is.EqualTo("feed.import"));

    [TestCase("{\"companyId\":615,\"CompanyId\":1}"), Parallelizable, Category("Unit")]
    [TestCase("{\"a\":[{\"b\":{\"companyId\":615,\"COMPANYID\":1}}]}")]
    public void Freeze_NamesThatDifferOnlyInCaseAreRefused_AlsoDeepInside(string body) =>
        Assert.That(Refused(Call("POST", "/v1/items", body)), Does.Contain("twice"));

    [Test, Parallelizable, Category("Unit")]
    public void Freeze_DoubledNameIsFoundOnTheText_IsRefused() {
        Assert.That(Refused(Call("POST", "/v1/items", "{\"companyId\":615,\"companyId\":1}")), Does.Contain("twice"));
        Assert.That(Refused(Call("POST", "/v1/items", "{\"companyId\":615,\"company\\u0049d\":1}")), Does.Contain("twice"));
        Assert.That(Refused(Change("/v1/specs/1", null, "{\"a\":1,\"a\":2}", "x")), Does.Contain("twice"));
    }

    [TestCase("{\"name\":\"\\u202eabc\"}"), Parallelizable, Category("Unit")]
    [TestCase("{\"name\":\"\u0430\"}")]
    [TestCase("{\"\\u0430\":1}")]
    [TestCase("{\"name\":\"a\\rb\"}")]
    [TestCase("{\"name\":\"\\u00d7\"}")]
    [TestCase("\"\\u200b\"")]
    [TestCase("{\"name\":\"\\u201d\"}")]
    [TestCase("{\"name\":\"\u201d\"}")]
    [TestCase("{\"name\":\"\\u2010\"}")]
    [TestCase("{\"name\":\"\\u2012\"}")]
    [TestCase("{\"name\":\"\\u2015\"}")]
    [TestCase("{\"name\":\"\\u2212\"}")]
    [TestCase("{\"name\":\"\\u201b\"}")]
    [TestCase("{\"name\":\"\\u201f\"}")]
    [TestCase("{\"name\":\"\\u2025\"}")]
    [TestCase("{\"name\":\"\\u00a0\"}")]
    [TestCase("{\"name\":\"\\u2009\"}")]
    [TestCase("{\"name\":\"\\u202f\"}")]
    [TestCase("{\"name\":\"\\u00ad\"}")]
    [TestCase("{\"name\":\"\\u2066\"}")]
    public void Freeze_ForeignLettersAreRefusedAlsoAsEscapes_InBodies(string body) =>
        Assert.That(Refused(Call("POST", "/v1/items", body)), Does.Contain("may only hold printable ASCII"));

    [TestCase('\u00a7'), Parallelizable, Category("Unit")]
    [TestCase('\u00ab')]
    [TestCase('\u00b0')]
    [TestCase('\u00bb')]
    [TestCase('\u2013')]
    [TestCase('\u2014')]
    [TestCase('\u2018')]
    [TestCase('\u2019')]
    [TestCase('\u201a')]
    [TestCase('\u201c')]
    [TestCase('\u201e')]
    [TestCase('\u2026')]
    [TestCase('\u2039')]
    [TestCase('\u203a')]
    [TestCase('\u20ac')]
    public void Freeze_GermanPunctuationInAValue_IsTakenLiteralAndEscaped(char sign) {
        string literal = $"{{\"a\":\"x{sign}y\"}}";

        Assert.That(Freeze(Call("POST", "/v1/items", literal)).Single().Body, Is.EqualTo(literal));
        Assert.That(Freeze(Call("POST", "/v1/items", $"{{\"a\":\"x\\u{(int)sign:x4}y\"}}")).Single().Body, Is.EqualTo(literal));
    }

    [Test, Parallelizable, Category("Unit")]
    public void Freeze_GermanPunctuationInOldNewAndExpectedValues_IsTaken() {
        const string value = "\"Egal \u2013 Umzug m\u00f6glich\"";

        ScriptStep change = Freeze(Change("/v1/specs/1", value, value, "a")).Single();
        ScriptCondition condition = Condition("PATCH", "/v1/items/1", "{\"a\":1}", When("/v1/items/1", "value", value, "a"));

        Assert.That(change.Old, Is.EqualTo(value));
        Assert.That(change.New, Is.EqualTo(value));
        Assert.That(condition.Value, Is.EqualTo(value));
    }

    [TestCase("{\"a\u2013b\":1}"), Parallelizable, Category("Unit")]
    [TestCase("{\"a\\u2013b\":1}")]
    [TestCase("[{\"x\":{\"\u20ac\":1}}]")]
    public void Freeze_GermanPunctuationInAPropertyName_IsRefused(string body) =>
        Assert.That(Refused(Call("POST", "/v1/items", body)), Does.Contain("may only hold printable ASCII"));

    [Test, Parallelizable, Category("Unit")]
    public void Freeze_ForeignLettersInAFieldName_IsRefused() {
        Assert.That(Refused(Change("/v1/specs/1", null, "1", "a\u2013b")), Does.Contain("may only hold printable ASCII"));
        Assert.That(Refused(Change("/v1/specs/1", null, "1", "\u0430")), Does.Contain("may only hold printable ASCII"));
        Assert.That(Refused(Call("POST", "/v1/items", null, When("/v1/items/1", "empty", null, "\u0430"))),
            Does.Contain("may only hold printable ASCII"));
    }

    [Test, Parallelizable, Category("Unit")]
    public void Freeze_Body_IsNormalisedWithItsNumbersAsWritten() {
        ScriptStep step = Freeze(Call("POST", "/v1/items",
            "{ \"a\": 5.0, \"b\": 0.10, \"c\": 123456789012345678901234567890, \"d\": \"G\\u00fcte <&>\\n\" }")).Single();

        Assert.That(step.Body, Is.EqualTo("{\"a\":5.0,\"b\":0.10,\"c\":123456789012345678901234567890,\"d\":\"G\u00fcte <&>\\n\"}"));
    }

    [Test, Parallelizable, Category("Unit")]
    public void Freeze_NotJson_IsRefused() =>
        Assert.That(Refused(Call("POST", "/v1/items", "{a:1}")), Is.EqualTo("The body is not JSON"));

    [TestCase("/v1/items/1", "name", "value", true), Parallelizable, Category("Unit")]
    [TestCase("/v1/items/1", "Name", "value", true)]
    [TestCase("/v1/items/1", "name", "missing", true)]
    [TestCase("/v1/items/1", "name", "empty", true)]
    [TestCase("/v1/items/2", "name", "value", false)]
    [TestCase("/v1/items/1?v=0", "name", "value", false)]
    [TestCase("/v1/items/1", "other", "value", false)]
    public void Freeze_CheckOfAnotherRecordIsNotCalledOldValue_NorOfAnotherField(string read, string field, string expect, bool oldValue) {
        ScriptCondition condition = Condition("PATCH", "/v1/items/1", "{\"name\":\"new\"}",
            When(read, expect, expect == "value" ? "\"old\"" : null, field));

        Assert.That(condition.OldValue, Is.EqualTo(oldValue));
    }

    [TestCase("{\"job\":{\"salary\":2}}", true, "job", "salary"), Parallelizable, Category("Unit")]
    [TestCase("{\"job\":{\"title\":2}}", false, "job", "salary")]
    [TestCase("{\"job\":null}", false, "job", "salary")]
    [TestCase("[{\"op\":\"replace\",\"path\":\"/Job/Salary\",\"value\":2}]", true, "job", "salary")]
    [TestCase("[{\"op\":\"replace\",\"path\":\"/job/title\",\"value\":2}]", false, "job", "salary")]
    public void Freeze_CheckOfAFieldTheCallDoesNotWriteIsNotCalledOldValue_ForNestedAndPatch(string body, bool oldValue, string first,
        string second) =>
        Assert.That(Condition("PATCH", "/v1/items/1", body, When("/v1/items/1", "value", "1", first, second)).OldValue, Is.EqualTo(oldValue));

    [Test, Parallelizable, Category("Unit")]
    public void Freeze_CountCondition_IsNeverCalledOldValue() =>
        Assert.That(Condition("PATCH", "/v1/items/1", "{\"list\":[]}", When("/v1/items/1", "count", "0", "list")).OldValue, Is.False);

    [TestCase("/v1/items/1"), Parallelizable, Category("Unit")]
    [TestCase("/v1/items/1?detail=true")]
    public void Freeze_ConditionOnAPathWrittenEarlierIsRefused_WithTheHint(string read) {
        Assert.That(Refused(Call("PATCH", "/v1/items/1", "{}"), Call("POST", "/v1/items", null, When(read, "empty", null, "a"))),
            Does.Contain("second request after this one has run"));
        Assert.That(Refused(Change("/v1/specs/1", "1", "2", "a"), Change("/v1/specs/1", "1", "2", "b")), Does.Contain("second request"));
    }

    [Test, Parallelizable, Category("Unit")]
    public void Freeze_ReadOfAnEarlierWrittenPathInOtherCase_IsRefused() {
        Assert.That(Refused(Call("PATCH", "/v1/items/ab", "{}"), Call("POST", "/v1/items", null, When("/v1/items/AB", "empty", null, "a"))),
            Does.Contain("second request"));
        Assert.That(Refused(Change("/v1/specs/ab", "1", "2", "a"), Change("/v1/specs/AB", "1", "2", "b")), Does.Contain("second request"));
    }

    [Test, Parallelizable, Category("Unit")]
    public void Freeze_ChangeOneFieldOnlyOnAllowedPaths_IsRefusedElsewhere() {
        Assert.That(Freeze(Change("/v1/specs/1", "1", "2", "a")).Single().Method, Is.EqualTo("PUT"));
        Assert.That(Refused(Change("/v1/items/1", "1", "2", "a")), Does.Contain("not allowed on"));
        Assert.That(Refused(Call("PUT", "/v1/specs/1", "{}")), Does.Contain("only allowed as changing one field"));
    }

    [Test, Parallelizable, Category("Unit")]
    public void Freeze_ChangeOnALineWithABodyLimit_IsRefused() {
        using ApiStandIn api = new(tls: false);
        ScriptAccess access = For(api);
        access.Paths.Single(line => line.ChangeField).Require = ["reason"];

        Assert.That(() => ScriptStepCheck.Freeze([Change("/v1/specs/1", "1", "2", "a")], access),
            Throws.ArgumentException.With.Message.Contains("not allowed on"));
    }

    [Test, Parallelizable, Category("Unit")]
    public void Freeze_ChangeWithoutReadPermission_IsRefused() {
        using ApiStandIn api = new(tls: false);
        ScriptAccess access = For(api);
        access.Paths = access.Paths.Where(line => line.Method != "GET").ToArray();

        Assert.That(() => ScriptStepCheck.Freeze([Change("/v1/specs/1", "1", "2", "a")], access),
            Throws.ArgumentException.With.Message.Contains("GET /v1/specs/1 is not allowed"));
    }

    [Test, Parallelizable, Category("Unit")]
    public void Freeze_MarksOfTheLine_AreFrozen() {
        ScriptStep[] steps = Freeze(Call("PATCH", "/v1/items/1", "{}"), Call("POST", "/v1/items"));

        Assert.That(steps.Select(step => step.KeepsWorking), Is.EqualTo(new[] { true, false }));
        Assert.That(steps[0].Notes, Is.Empty);
    }

    [TestCase("/monthlybudget", "250"), Parallelizable, Category("Unit")]
    [TestCase("/monthlyBudget", "250")]
    [TestCase("/AutoRefill", "true")]
    public void Freeze_ListedPatchPath_IsAllowedWithTheNote(string target, string value) {
        ScriptStep step = Freeze(Call("PATCH", "/v1/accounts/5", $"[{{\"op\":\"replace\",\"path\":\"{target}\",\"value\":{value}}}]",
            When("/v1/accounts/5", "missing", null, target.TrimStart('/')))).Single();

        Assert.That(step.Notes, Is.EqualTo(new[] { RefillNote }));
    }

    [TestCase("[{\"op\":\"add\",\"path\":\"/amount\",\"value\":5}]"), Parallelizable, Category("Unit")]
    [TestCase("[{\"op\":\"add\",\"path\":\"/Amount\",\"value\":5}]")]
    [TestCase("[{\"op\":\"add\",\"Path\":\"/AMOUNT\",\"value\":5}]")]
    [TestCase("[{\"op\":\"replace\",\"path\":\"/monthlybudget\",\"value\":1},{\"op\":\"remove\",\"path\":\"/amount\",\"value\":5}]")]
    [TestCase("[{\"op\":\"replace\",\"path\":\"amount\",\"value\":5}]")]
    [TestCase("[{\"op\":\"replace\",\"path\":\"/monthlybudget/\",\"value\":5}]")]
    [TestCase("[{\"op\":\"replace\",\"path\":\"/name\",\"value\":\"x\"}]")]
    [TestCase("[{\"op\":\"move\",\"path\":\"/monthlybudget\",\"from\":\"/amount\"}]")]
    [TestCase("[{\"op\":\"replace\",\"value\":5}]")]
    [TestCase("[\"/monthlybudget\"]")]
    [TestCase("{\"amount\":5}")]
    [TestCase("{\"monthlybudget\":5}")]
    [TestCase(null)]
    public void Freeze_OtherPatchTarget_IsRefused(string? body) =>
        Assert.That(Refused(Call("PATCH", "/v1/accounts/5", body)),
            Does.Contain("takes a JSON Patch list which replaces /monthlybudget, /autorefill only, each once with its new value"));

    [TestCase("[{\"op\":\"replace\",\"path\":\"/monthlybudget\"}]"), Parallelizable, Category("Unit")]
    [TestCase("[]")]
    public void Freeze_WalletPatchWithoutANewValue_IsRefused(string body) =>
        Assert.That(Refused(Call("PATCH", "/v1/accounts/5", body, When("/v1/accounts/5", "value", "1", "monthlyBudget"))),
            Does.Contain("with its new value"));

    [Test, Parallelizable, Category("Unit")]
    public void Freeze_WalletPatchWritingNull_NamesItsNewValue() =>
        Assert.That(Freeze(Call("PATCH", "/v1/accounts/5", "[{\"op\":\"replace\",\"path\":\"/monthlybudget\",\"value\":null}]",
            When("/v1/accounts/5", "value", "1", "monthlyBudget"))), Has.Length.EqualTo(1));

    [TestCase("{\"walletId\":5,\"amount\":10}"), Parallelizable, Category("Unit")]
    [TestCase("{\"amount\":10,\"bookingKey\":\"\"}")]
    [TestCase("{\"amount\":10,\"bookingKey\":\"  \"}")]
    [TestCase("{\"amount\":10,\"bookingKey\":null}")]
    [TestCase(null)]
    public void Freeze_BookingWithoutKey_IsRefused(string? body) =>
        Assert.That(Refused(Call("POST", "/v1/accounts/transactions", body)), Does.Contain("needs 'bookingKey'"));

    [TestCase("\"amount\":-10"), Parallelizable, Category("Unit")]
    [TestCase("\"amount\":-10,\"exact\":false")]
    [TestCase("\"amount\":-10,\"exact\":\"true\"")]
    [TestCase("\"Amount\":-0.5")]
    public void Freeze_NegativeAmountWithoutExact_IsRefused(string fields) =>
        Assert.That(Refused(Call("POST", "/v1/accounts/transactions", $"{{\"bookingKey\":\"w5-2027-01\",{fields}}}")),
            Does.Contain("needs 'exact': true"));

    [Test, Parallelizable, Category("Unit")]
    public void Freeze_AmountAsText_IsRefused() =>
        Assert.That(Refused(Call("POST", "/v1/accounts/transactions", "{\"bookingKey\":\"k\",\"amount\":\"-10\"}")),
            Does.Contain("has to be a number"));

    [TestCase("\"amount\":10"), Parallelizable, Category("Unit")]
    [TestCase("\"amount\":-10,\"exact\":true")]
    [TestCase("\"Amount\":-10,\"Exact\":true")]
    public void Freeze_BookingWithKey_IsAllowed(string fields) {
        ScriptStep step = Freeze(Call("POST", "/v1/accounts/transactions", $"{{\"bookingKey\":\"w5-2027-01\",{fields}}}")).Single();

        Assert.That(step.Notes, Is.EqualTo(new[] { "Books money" }));
    }

    [Test, Parallelizable, Category("Unit")]
    public void Freeze_StepCountAndLength_AreLimited() {
        ScriptStepParameters step = Call("POST", "/v1/items");

        Assert.That(Freeze(Enumerable.Repeat(step, 50).ToArray()), Has.Length.EqualTo(50));
        Assert.That(Refused(Enumerable.Repeat(step, 51).ToArray()), Does.Contain("1 to 50 steps"));
        Assert.That(Refused(), Does.Contain("1 to 50 steps"));
        int rest = 20_000 - "POST".Length - "/v1/items".Length;
        Assert.That(Freeze(Call("POST", "/v1/items", $"\"{new string('a', rest - 2)}\"")), Has.Length.EqualTo(1));
        Assert.That(Refused(Call("POST", "/v1/items", $"\"{new string('a', rest - 1)}\"")), Does.Contain("20000 characters"));
    }

    [Test, Parallelizable, Category("Unit")]
    public void Freeze_MixedOrUnfinishedForms_AreRefused() {
        ScriptStepParameters both = Change("/v1/specs/1", "1", "2", "a");
        both.Method = "PUT";

        Assert.That(Refused(both), Does.Contain("takes a path, a field, an old and a new value only"));
        Assert.That(Refused(Change("/v1/specs/1", "1", null!, "a")), Does.Contain("needs a new value"));
        Assert.That(Refused(new ScriptStepParameters { Method = "POST", Path = "/v1/items", New = "1" }), Does.Contain("no old and new value"));
        Assert.That(Refused(Change("/v1/specs/1", "1", "2")), Does.Contain("named by a list of names"));
    }

    [TestCase("value", null), Parallelizable, Category("Unit")]
    [TestCase("empty", "1")]
    [TestCase("count", "-1")]
    [TestCase("count", null)]
    [TestCase("equals", "1")]
    public void Freeze_MalformedCondition_IsRefused(string expect, string? value) =>
        Assert.That(Refused(Call("POST", "/v1/items", null, When("/v1/items/1", expect, value, "a"))), Does.Contain("condition expect"));
}
