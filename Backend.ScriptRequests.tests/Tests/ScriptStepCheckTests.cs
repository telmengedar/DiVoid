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

    static ScriptCondition Condition(string method, string path, string body, ScriptConditionParameters condition) =>
        Freeze(Call(method, path, body, condition)).Single().Conditions.Single();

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
    public void Freeze_ForeignLettersAreRefusedAlsoAsEscapes_InBodies(string body) =>
        Assert.That(Refused(Call("POST", "/v1/items", body)), Does.Contain("may only hold printable ASCII"));

    [Test, Parallelizable, Category("Unit")]
    public void Freeze_ForeignLettersInAFieldName_IsRefused() {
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
            Does.Contain("second request"));
        Assert.That(Refused(Change("/v1/specs/1", "1", "2", "a"), Change("/v1/specs/1", "1", "2", "b")), Does.Contain("second request"));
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
        ScriptStep step = Freeze(Call("PATCH", "/v1/accounts/5", $"[{{\"op\":\"replace\",\"path\":\"{target}\",\"value\":{value}}}]")).Single();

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
        Assert.That(Refused(Call("PATCH", "/v1/accounts/5", body)), Does.Contain("takes a JSON Patch list of /monthlybudget, /autorefill only"));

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

        Assert.That(Freeze(Enumerable.Repeat(step, 10).ToArray()), Has.Length.EqualTo(10));
        Assert.That(Refused(Enumerable.Repeat(step, 11).ToArray()), Does.Contain("1 to 10 steps"));
        Assert.That(Refused(), Does.Contain("1 to 10 steps"));
        Assert.That(Refused(Call("POST", "/v1/items", $"\"{new string('a', 4000)}\"")), Does.Contain("4000 characters"));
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
