using Backend.Models.ScriptRequests;
using Backend.Services.ScriptRequests;

namespace Backend.tests.Tests;

/// <summary>Which changing statements are taken.</summary>
[TestFixture, Parallelizable]
public sealed class ScriptChangeCheckTests {
    [TestCase("UPDATE applicationtransmission SET message = NULL WHERE id IN (19634, 19726)", "update"), Parallelizable, Category("Unit")]
    [TestCase("update feedsourcehost set mode = 7 where id = 16 AND host = 'cockpit.example' AND mode = 3;", "update")]
    [TestCase("UPDATE item SET name = 'SELECT now() $1 :: FROM' WHERE (id = 1 OR id = 2) AND NOT (name = 'it''s')", "update")]
    [TestCase("UPDATE item\nSET\t(name, secret) = ('a', 'b'), changed = CURRENT_TIMESTAMP WHERE VALUES (1) = (1)", "update")]
    [TestCase("INSERT INTO wallettransaction (walletid, time, amount) VALUES (7, TIMESTAMP '2026-12-31 22:00:00', 2183.05), (7, NULL, -2183.05)",
        "insert")]
    [TestCase("insert into public.item as i (id) values (3) on conflict do nothing", "insert")]
    [TestCase("INSERT INTO \"public\".\"item\" VALUES (3)", "insert")]
    [TestCase("DELETE FROM public.item WHERE id = 1", "delete")]
    [TestCase("DELETE FROM ONLY public.item WHERE price > .5 AND(id = 1. OR(id = 2.25))", "delete")]
    [TestCase("INSERT INTO item (id) VALUES (3) ON CONFLICT ON CONSTRAINT item_pkey DO UPDATE SET (name, secret) = ('a', 'b')", "insert")]
    [TestCase("INSERT INTO item (id) VALUES (1) ON CONFLICT (id) DO UPDATE SET name = excluded.name", "insert")]
    [TestCase("UPDATE item SET name = (SELECT name FROM other WHERE other.id = item.id)", "update")]
    [TestCase("UPDATE public.item i SET name = lower(trim(o.name)), at = now() FROM other o WHERE i.id = o.id", "update")]
    [TestCase("UPDATE item SET name = CAST(id AS text), secret = id::text WHERE name IS DISTINCT FROM 'returning'", "update")]
    [TestCase("UPDATE item SET \"returning\" = (1).abs WHERE id = ANY (ARRAY[1, 2])", "update")]
    [TestCase("INSERT INTO item TABLE other", "insert")]
    [TestCase("INSERT INTO item (id) SELECT id FROM other WHERE EXISTS (SELECT 1)", "insert")]
    [TestCase("DELETE FROM item USING other WHERE item.id = other.id", "delete")]
    [TestCase("UPDATE item SET name = now() WHERE set(1) = 1", "update")]
    [TestCase("UPDATE item SET name = \"item\".\"row_to_json\"", "update")]
    public void Freeze_StatementWithItsValuesWritten_NamesWhatHappensToTheRows(string statement, string kind) {
        ScriptChange change = ScriptChangeCheck.Freeze(statement, "public.item", 2);

        Assert.That(change.Kind, Is.EqualTo(kind));
        Assert.That(change.Table, Is.EqualTo("public.item"));
        Assert.That(change.Rows, Is.EqualTo(2));
    }

    [TestCase("SELECT 1"), Parallelizable, Category("Unit")]
    [TestCase("TRUNCATE item")]
    [TestCase("DROP TABLE item")]
    [TestCase("ALTER TABLE item ADD extra int")]
    [TestCase("CREATE TABLE extra (id int)")]
    [TestCase("GRANT ALL ON item TO PUBLIC")]
    [TestCase("MERGE INTO item USING item AS other ON true WHEN MATCHED THEN DELETE")]
    [TestCase("COMMIT; DELETE FROM item")]
    [TestCase("(DELETE FROM item)")]
    [TestCase("")]
    [TestCase(null)]
    public void Freeze_OnlyInsertUpdateDeleteAreAccepted_RefusesEveryOther(string? statement) {
        ArgumentException refusal = Assert.Throws<ArgumentException>(() => ScriptChangeCheck.Freeze(statement, "public.item", 1))!;

        Assert.That(refusal.Message, Does.Contain("begins with INSERT, UPDATE or DELETE"));
    }

    [TestCase("DELETE FROM item RETURNING id"), Parallelizable, Category("Unit")]
    [TestCase("UPDATE item SET name = 'x' returning *")]
    [TestCase("INSERT INTO item (id) VALUES (1)Returning(id)")]
    [TestCase("UPDATE item SET id = 1RETURNING id")]
    public void Freeze_StatementWhichReturnsRows_IsRefused(string statement) {
        Assert.That(() => ScriptChangeCheck.Freeze(statement, "public.item", 1),
            Throws.ArgumentException.With.Message.Contains("'RETURNING'"));
    }

    [TestCase("WITH a AS (DELETE FROM item) UPDATE item SET name = 'x'"), Parallelizable, Category("Unit")]
    [TestCase("\"UPDATE\" item SET name = 'x'")]
    public void Freeze_StatementBeginningWithSomethingElse_IsRefused(string statement) {
        Assert.That(() => ScriptChangeCheck.Freeze(statement, "public.item", 1),
            Throws.ArgumentException.With.Message.Contains("begins with INSERT, UPDATE or DELETE"));
    }

    [TestCase("UPDATE item SET name = 'a\nb'", "without a line break"), Parallelizable, Category("Unit")]
    [TestCase("UPDATE item SET name = 'open", "without a line break")]
    [TestCase("UPDATE item SET name = $$x$$", "$ is not allowed")]
    [TestCase("UPDATE item SET name = $1", "$ is not allowed")]
    [TestCase("UPDATE \"it em\" SET name = 'x'", "quoted name")]
    [TestCase("UPDATE item SET name = E'x'", "in front of it")]
    [TestCase("UPDATE item SET name = U&'x'", "in front of it")]
    [TestCase("UPDATE item SET name = B'1'", "in front of it")]
    [TestCase("UPDATE item SET name = U&\"setval\" UESCAPE 'z' ('item_ids', 500)", "in front of it")]
    [TestCase("UPDATE item SET U&\"z0073ecret\" UESCAPE 'z' = 'y'", "in front of it")]
    [TestCase("UPDATE item SET name = U&\"bump\"()", "in front of it")]
    public void Freeze_TextValueWithLineBreakOrOtherForm_IsRefused(string statement, string rule) {
        ArgumentException refusal = Assert.Throws<ArgumentException>(() => ScriptChangeCheck.Freeze(statement, "public.item", 1))!;

        Assert.That(refusal.Message, Does.Contain(rule));
    }

    [TestCase("UPDATE item SET name = 'x' -- all", "comment"), Parallelizable, Category("Unit")]
    [TestCase("UPDATE item SET name = '/*'", "comment")]
    [TestCase("UPDATE item SET name = '\u0430'", "may only hold")]
    [TestCase("UPDATE item SET name = 'x'\r\n", "may only hold")]
    public void Freeze_StatementWithCommentOrForeignLetters_IsRefused(string statement, string rule) {
        ArgumentException refusal = Assert.Throws<ArgumentException>(() => ScriptChangeCheck.Freeze(statement, "public.item", 1))!;

        Assert.That(refusal.Message, Does.Contain(rule));
    }

    [Test, Parallelizable, Category("Unit")]
    public void Freeze_StatementOverTheLengthOrLineLimit_IsRefused() {
        string longest = "UPDATE item SET name = '".PadRight(1999, 'a') + "'";
        string tallest = "DELETE FROM item" + new string('\n', 59);

        Assert.That(ScriptChangeCheck.Freeze(longest, "public.item", 1).Kind, Is.EqualTo("update"));
        Assert.That(ScriptChangeCheck.Freeze(tallest, "public.item", 1).Kind, Is.EqualTo("delete"));
        Assert.That(() => ScriptChangeCheck.Freeze(longest + " ", "public.item", 1), Throws.ArgumentException.With.Message.Contains("2000"));
        Assert.That(() => ScriptChangeCheck.Freeze(tallest + "\n", "public.item", 1), Throws.ArgumentException.With.Message.Contains("60"));
    }

    [TestCase(null), Parallelizable, Category("Unit")]
    [TestCase("item")]
    [TestCase("db.public.item")]
    [TestCase("public.it em")]
    [TestCase("public.\"item\"")]
    [TestCase("public.item\n")]
    public void Freeze_TableNotWrittenAsSchemaAndName_IsRefused(string? table) {
        Assert.That(() => ScriptChangeCheck.Freeze("DELETE FROM item", table, 1),
            Throws.ArgumentException.With.Message.Contains("schema.name"));
    }

    [TestCase(null), Parallelizable, Category("Unit")]
    [TestCase(0L)]
    [TestCase(-1L)]
    public void Freeze_NoRowStated_IsRefused(long? rows) {
        Assert.That(() => ScriptChangeCheck.Freeze("DELETE FROM item", "public.item", rows),
            Throws.ArgumentException.With.Message.Contains("how many rows"));
    }
}
