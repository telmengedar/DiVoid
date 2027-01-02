using System.Net;
using Backend.Models.ScriptRequests;
using Backend.Services.ScriptRequests;
using Backend.tests.Fixtures;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using static Backend.tests.Fixtures.ScriptQueryRequests;

namespace Backend.tests.Tests;

/// <summary>A change from its Yes to its end, against a real PostgreSQL.</summary>
[TestFixture, Parallelizable]
public sealed class ScriptChangeRunTests {
    const string Unchanged = "1:first,2:second";

    static async Task<string> ToldAsync(ScriptRequestFixture fixture) => (await fixture.MessagesAsync()).Single().Body;

    static async Task UntilAsync(Func<bool> reached) {
        for (int attempt = 0; attempt < 250; attempt++) {
            if (reached())
                return;
            await Task.Delay(20);
        }

        Assert.Fail("The awaited state was not reached.");
    }

    static void Related(QueryDatabase database, string definition) {
        database.Execute(definition);
        database.Execute($"GRANT ALL ON ALL TABLES IN SCHEMA public TO {database.Login}");
    }

    static void Trigger(QueryDatabase database, string body, string when = "AFTER UPDATE ON item FOR EACH STATEMENT",
        string kind = "TRIGGER") {
        database.Execute($"CREATE FUNCTION triggered() RETURNS trigger LANGUAGE plpgsql AS $f$ BEGIN {body}; RETURN NEW; END $f$");
        database.Execute($"CREATE {kind} triggered {when} EXECUTE FUNCTION triggered()");
    }

    static void AtCommit(QueryDatabase database, string query) =>
        Trigger(database, $"EXECUTE 'DECLARE at_commit CURSOR WITH HOLD FOR {query}'");

    static long Others(QueryDatabase database) => database.Scalar<long>("SELECT count(*) FROM other");

    [TestCase("UPDATE item SET name = 'new' WHERE id = 1", 1, "1:new,2:second", "1 row changed in public.item"),
     Parallelizable, Category("Unit")]
    [TestCase("INSERT INTO item (id, name) VALUES (3, 'c'), (4, 'd');", 2, "1:first,2:second,3:c,4:d", "2 rows added in public.item")]
    [TestCase("DELETE FROM item WHERE id IN (2)", 1, "1:first", "1 row deleted in public.item")]
    public async Task RunAsync_AsManyRowsAsStated_CommitsAndSaysHowMany(string statement, long rows, string items, string said) {
        using QueryDatabase database = new(writes: true);
        using ScriptRequestFixture fixture = await ChangingHostAsync(database);

        ScriptRequest row = await ChangeAsync(fixture, statement, rows);

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Succeeded), row.Output);
        Assert.That(row.Output, Is.EqualTo(said));
        Assert.That(database.Items(), Is.EqualTo(items));
        Assert.That(await ToldAsync(fixture), Is.EqualTo(
            $"Script request {row.Id} was released.\nState: succeeded\nPage: /script-requests/{row.Id}"));
    }

    [TestCase("UPDATE item SET name = 'x'", 1, 2, "2 rows changed"), Parallelizable, Category("Unit")]
    [TestCase("UPDATE item SET name = 'x'", 3, 2, "2 rows changed")]
    [TestCase("DELETE FROM item WHERE id = 1", 2, 1, "1 row deleted")]
    [TestCase("INSERT INTO item (id) VALUES (3), (4)", 1, 2, "2 rows added")]
    public async Task RunAsync_StatementWithOtherRowCount_ChangesNothing(string statement, long rows, long reported, string would) {
        using QueryDatabase database = new(writes: true);
        using ScriptRequestFixture fixture = await ChangingHostAsync(database);

        ScriptRequest row = await ChangeAsync(fixture, statement, rows);

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Failed), row.Output);
        Assert.That(row.Output, Does.StartWith($"Nothing changed. Stated: {rows} row"));
        Assert.That(row.Output, Does.EndWith($"The statement reported {reported} and would have changed: {would} in public.item"));
        Assert.That(database.Items(), Is.EqualTo(Unchanged));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RunAsync_AnotherRowChangedInPlaceOfTheNamedOne_ChangesNothing() {
        using QueryDatabase database = new(writes: true);
        Trigger(database, "IF OLD.id = 1 THEN UPDATE item SET name = 'wrong' WHERE id = 2; RETURN NULL; END IF",
            "BEFORE UPDATE ON item FOR EACH ROW");
        using ScriptRequestFixture fixture = await ChangingHostAsync(database);

        ScriptRequest row = await ChangeAsync(fixture, "UPDATE item SET name = 'x' WHERE id = 1");

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Failed), row.Output);
        Assert.That(row.Output, Does.EndWith("The statement reported 0 and would have changed: 1 row changed in public.item"));
        Assert.That(database.Items(), Is.EqualTo(Unchanged));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RunAsync_ConstraintNameWithALineBreak_IsNotTold() {
        using QueryDatabase database = new(writes: true);
        Trigger(database, "RAISE EXCEPTION 'closed' USING CONSTRAINT = E'closed\\n'", "BEFORE UPDATE ON item FOR EACH ROW");
        using ScriptRequestFixture fixture = await ChangingHostAsync(database);

        ScriptRequest row = await ChangeAsync(fixture, "UPDATE item SET name = 'x' WHERE id = 1");

        Assert.That(row.Output, Is.EqualTo("error P0001: the database refused the statement\nNothing changed."));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task CommitAsync_StoppedAfterTheCount_SendsNoCommit() {
        using QueryDatabase database = new(writes: true);
        using CancellationTokenSource stop = new();
        using ILoggerFactory logs = LoggerFactory.Create(builder =>
            builder.SetMinimumLevel(LogLevel.Information).AddProvider(new CancelOnLog("pg_stat_xact_all_tables", stop, 2)));
        NpgsqlDataSourceBuilder source = new(database.ConnectionString);
        source.UseLoggerFactory(logs);
        await using NpgsqlDataSource data = source.Build();
        await using NpgsqlConnection connection = await data.OpenConnectionAsync();
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync();
        ScriptChange change = new() { Kind = "update", Table = "public.item", Rows = 1 };

        Assert.That(async () => await ScriptStatement.CommitAsync(1, transaction, "UPDATE item SET name = 'x' WHERE id = 1", change,
            NullLogger.Instance, stop.Token), Throws.InstanceOf<OperationCanceledException>());
        Assert.That(stop.IsCancellationRequested, Is.True);
        await using (NpgsqlCommand read = new("SELECT name FROM item WHERE id = 1", connection, transaction))
            Assert.That(await read.ExecuteScalarAsync(), Is.EqualTo("x"));
        await transaction.RollbackAsync();
        Assert.That(database.Items(), Is.EqualTo(Unchanged));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RunAsync_StatementWhichTouchesNoRow_ChangesNothing() {
        using QueryDatabase database = new(writes: true);
        using ScriptRequestFixture fixture = await ChangingHostAsync(database);

        ScriptRequest row = await ChangeAsync(fixture, "DELETE FROM item WHERE id = 9");

        Assert.That(row.Output, Is.EqualTo(
            "Nothing changed. Stated: 1 row deleted in public.item and nothing else.\nThe statement reported 0 and would have changed: nothing"));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RunAsync_RowsOfAnotherTableThanStated_ChangesNothing() {
        using QueryDatabase database = new(writes: true);
        Related(database, "CREATE TABLE other (id int); INSERT INTO other VALUES (1)");
        using ScriptRequestFixture fixture = await ChangingHostAsync(database);

        ScriptRequest row = await ChangeAsync(fixture, "DELETE FROM other");

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Failed), row.Output);
        Assert.That(row.Output, Does.EndWith("would have changed: 1 row deleted in public.other"));
        Assert.That(Others(database), Is.EqualTo(1));
    }

    [TestCase("ON DELETE CASCADE", "2 rows deleted in public.other"), Parallelizable, Category("Unit")]
    [TestCase("ON DELETE SET NULL", "2 rows changed in public.other")]
    public async Task RunAsync_CascadingChangeInAnotherTable_IsRolledBackAndNamed(string action, string named) {
        using QueryDatabase database = new(writes: true);
        Related(database, $"CREATE TABLE other (id int, item int REFERENCES item (id) {action}); INSERT INTO other VALUES (1, 1), (2, 1)");
        using ScriptRequestFixture fixture = await ChangingHostAsync(database);

        ScriptRequest row = await ChangeAsync(fixture, "DELETE FROM item WHERE id = 1");

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Failed), row.Output);
        Assert.That(row.Output, Does.EndWith($"would have changed: 1 row deleted in public.item; {named}"));
        Assert.That(database.Items(), Is.EqualTo(Unchanged));
        Assert.That(database.Scalar<long>("SELECT count(*) FROM other WHERE item = 1"), Is.EqualTo(2));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RunAsync_CascadingDeleteWithinTheStatedTable_IsRolledBack() {
        using QueryDatabase database = new(writes: true);
        database.Execute("ALTER TABLE item ADD parent int REFERENCES item (id) ON DELETE CASCADE; UPDATE item SET parent = 1 WHERE id = 2");
        using ScriptRequestFixture fixture = await ChangingHostAsync(database);

        ScriptRequest row = await ChangeAsync(fixture, "DELETE FROM item WHERE id = 1");

        Assert.That(row.Output, Does.EndWith("The statement reported 1 and would have changed: 2 rows deleted in public.item"));
        Assert.That(database.Items(), Is.EqualTo(Unchanged));
    }

    [TestCase("TRIGGER", "AFTER UPDATE ON item FOR EACH STATEMENT"), Parallelizable, Category("Unit")]
    [TestCase("CONSTRAINT TRIGGER", "AFTER UPDATE ON item DEFERRABLE INITIALLY DEFERRED FOR EACH ROW")]
    public async Task RunAsync_TriggerWritingElsewhere_IsRolledBack(string kind, string when) {
        using QueryDatabase database = new(writes: true);
        Related(database, "CREATE TABLE other (id int)");
        Trigger(database, "INSERT INTO other VALUES (1)", when, kind);
        using ScriptRequestFixture fixture = await ChangingHostAsync(database);

        ScriptRequest row = await ChangeAsync(fixture, "UPDATE item SET name = 'x' WHERE id = 1");

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Failed), row.Output);
        Assert.That(row.Output, Does.Contain("1 row added in public.other"));
        Assert.That(Others(database), Is.Zero);
        Assert.That(database.Items(), Is.EqualTo(Unchanged));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RunAsync_TriggerCreatingAnObject_IsNotHiddenByTheCheck() {
        using QueryDatabase database = new(writes: true);
        database.Execute("CREATE FUNCTION triggered() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER AS $f$ BEGIN " +
                         "CREATE FUNCTION made() RETURNS int LANGUAGE sql AS 'SELECT 1'; RETURN NEW; END $f$; " +
                         "CREATE TRIGGER triggered AFTER UPDATE ON item FOR EACH STATEMENT EXECUTE FUNCTION triggered()");
        using ScriptRequestFixture fixture = await ChangingHostAsync(database);

        ScriptRequest row = await ChangeAsync(fixture, "UPDATE item SET name = 'x' WHERE id = 1");

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Failed), row.Output);
        Assert.That(row.Output, Does.Contain("1 row added in pg_catalog.pg_proc;"));
        Assert.That(database.Scalar<long>("SELECT count(*) FROM pg_proc WHERE proname = 'made'"), Is.Zero);
        Assert.That(database.Items(), Is.EqualTo(Unchanged));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RunAsync_ValuesFromAnotherTableAndItsJson_CommitsTheStatedRows() {
        using QueryDatabase database = new(writes: true);
        Related(database, "CREATE TABLE sent (id int PRIMARY KEY, created timestamp, clickid int, data text); " +
                          "CREATE TABLE click (id int, target int, type int, time timestamp); " +
                          "INSERT INTO sent SELECT n, '2000-01-01', 0, json_build_object('TargetId', n, 'Event', " +
                          "json_build_object('Timestamp', '2026-12-0' || n || 'T10:00:00.123Z'))::text FROM generate_series(1, 3) n; " +
                          "INSERT INTO click VALUES (11, 1, 2, '2026-12-01 10:00:00.123'), (12, 2, 2, '2026-12-02 10:00:00.123'), " +
                          "(13, 3, 1, '2026-12-03 10:00:00.123')");
        using ScriptRequestFixture fixture = await ChangingHostAsync(database);

        ScriptRequest row = await ChangeAsync(fixture,
            "UPDATE sent sa\nSET created = cic.time,\n    clickid = cic.id\nFROM click cic\n" +
            "WHERE sa.created='2000-01-01' AND sa.clickid=0\n  AND cic.type = 2\n" +
            "  AND cic.target = (sa.data::jsonb->>'TargetId')::int\n" +
            "  AND (cic.time AT TIME ZONE 'UTC') = (sa.data::jsonb->'Event'->>'Timestamp')::timestamptz;", 2, "public.sent");

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Succeeded), row.Output);
        Assert.That(database.Scalar<string>("SELECT string_agg(clickid::text, ',' ORDER BY id) FROM sent"), Is.EqualTo("11,12,0"));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RunAsync_ConditionWithSubSelects_CommitsTheStatedRows() {
        using QueryDatabase database = new(writes: true);
        Related(database, "CREATE TABLE click (id int, application int, settled bool, flags int, time timestamp); " +
                          "CREATE TABLE transmission (application int, status int, atsid text, message text); " +
                          "INSERT INTO click VALUES (1, 7, true, 0, '2026-12-05'), (2, 8, true, 0, '2026-12-06'), " +
                          "(3, 9, true, 0, '2026-11-06'); INSERT INTO transmission VALUES (7, 1, NULL, 'failed'), (8, 2, 'a', NULL)");
        using ScriptRequestFixture fixture = await ChangingHostAsync(database);

        ScriptRequest row = await ChangeAsync(fixture,
            "UPDATE click SET flags = flags | 1 WHERE id IN (SELECT c.id FROM click c WHERE c.settled AND (c.flags & 7) = 0 " +
            "AND c.time >= TIMESTAMP '2026-12-01' AND c.application IS NOT NULL)" +
            " AND NOT EXISTS (SELECT 1 FROM transmission t WHERE t.application = click.application AND (t.status IN (0, 2) " +
            "OR coalesce(t.atsid, '') <> '' OR coalesce(t.message, '') LIKE 'vendor-accepted%'))", 1, "public.click");

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Succeeded), row.Output);
        Assert.That(database.Scalar<string>("SELECT string_agg(flags::text, ',' ORDER BY id) FROM click"), Is.EqualTo("1,0,0"));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RunAsync_HistoryRowsThenTheChangeThroughThem_CommitsBoth() {
        using QueryDatabase database = new(writes: true);
        Related(database, "CREATE TABLE application (id int PRIMARY KEY, status int, message text); " +
                          "CREATE TABLE history (id int GENERATED ALWAYS AS IDENTITY, application int, status int, time timestamp); " +
                          "INSERT INTO application VALUES (1, 2, 'zur\u00fcck'), (2, 2, 'zur\u00fcck'), (3, 2, 'other')");
        using ScriptRequestFixture fixture = await ChangingHostAsync(database);

        ScriptRequest added = await ChangeAsync(fixture,
            "INSERT INTO history (application, status, time) SELECT id, -1, TIMESTAMP '2026-12-26 22:45:00' FROM application " +
            "WHERE message = 'zur' || chr(252) || 'ck' AND status = 2", 2, "public.history");
        ScriptRequest changed = await ChangeAsync(fixture,
            "UPDATE application a SET status = h.status FROM history h WHERE h.application = a.id " +
            "AND h.time = TIMESTAMP '2026-12-26 22:45:00' AND a.status = 2", 2, "public.application");

        Assert.That(added.State, Is.EqualTo(ScriptRequestState.Succeeded), added.Output);
        Assert.That(changed.State, Is.EqualTo(ScriptRequestState.Succeeded), changed.Output);
        Assert.That(database.Scalar<string>("SELECT string_agg(status::text, ',' ORDER BY id) FROM application"), Is.EqualTo("-1,-1,2"));
    }

    [TestCase("PERFORM lo_create(0)", "pg_catalog.pg_largeobject_metadata"), Parallelizable, Category("Unit")]
    [TestCase("TRUNCATE other", "pg_catalog.pg_class")]
    public async Task RunAsync_ChangeWhichCountsNoRowOfATableOfItsOwn_IsRolledBack(string body, string named) {
        using QueryDatabase database = new(writes: true);
        Related(database, "CREATE TABLE other (id int); INSERT INTO other VALUES (1)");
        Trigger(database, body);
        using ScriptRequestFixture fixture = await ChangingHostAsync(database);

        ScriptRequest row = await ChangeAsync(fixture, "UPDATE item SET name = 'x' WHERE id = 1");

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Failed), row.Output);
        Assert.That(row.Output, Does.Contain(named));
        Assert.That(Others(database), Is.EqualTo(1));
        Assert.That(database.Scalar<long>("SELECT count(*) FROM pg_largeobject_metadata"), Is.Zero);
        Assert.That(database.Items(), Is.EqualTo(Unchanged));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RunAsync_InsertWhichChangesAnExistingRowInstead_ChangesNothing() {
        using QueryDatabase database = new(writes: true);
        using ScriptRequestFixture fixture = await ChangingHostAsync(database);

        ScriptRequest row = await ChangeAsync(fixture,
            "INSERT INTO item (id) VALUES (1) ON CONFLICT ON CONSTRAINT item_pkey DO UPDATE SET name = 'x'");

        Assert.That(row.Output, Does.Contain("reported 1 and would have changed: 1 row changed in public.item"));
        Assert.That(database.Items(), Is.EqualTo(Unchanged));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RunAsync_LongValueInTheStatedTable_IsNoOtherTable() {
        using QueryDatabase database = new(writes: true);
        database.Execute("INSERT INTO item SELECT 3, 'long', string_agg(md5(n::text), '') FROM generate_series(1, 300) n");
        Assert.That(database.Scalar<long>(
            "SELECT pg_relation_size(reltoastrelid) FROM pg_class WHERE oid = 'item'::regclass"), Is.GreaterThan(0));
        using ScriptRequestFixture fixture = await ChangingHostAsync(database);

        ScriptRequest row = await ChangeAsync(fixture, "DELETE FROM item WHERE id = 3");

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Succeeded), row.Output);
        Assert.That(database.Items(), Is.EqualTo(Unchanged));
    }

    [TestCase("UPDATE item SET name = 'a' WHERE id = 1; UPDATE item SET name = 'b' WHERE id = 2", "42601"), Parallelizable, Category("Unit")]
    [TestCase("UPDATE item SET name = 'a' WHERE id = 1; COMMIT", "0A000")]
    [TestCase("UPDATE item SET name = 'a' WHERE id = 1; END; COMMIT", "42601")]
    public async Task RunAsync_SecondStatement_IsRefusedByTheServerAndChangesNothing(string statement, string code) {
        using QueryDatabase database = new(writes: true);
        using ScriptRequestFixture fixture = await ChangingHostAsync(database);

        ScriptRequest row = await ChangeAsync(fixture, statement);

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Failed), row.Output);
        Assert.That(row.Output, Is.EqualTo($"error {code}: the database refused the statement\nNothing changed."));
        Assert.That(database.Items(), Is.EqualTo(Unchanged));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RunAsync_LoginWhichSetsOtherTextRules_ReadsTextValuesAsShown() {
        using QueryDatabase database = new(writes: true);
        database.Execute($"ALTER ROLE {database.Login} SET standard_conforming_strings = off");
        using ScriptRequestFixture fixture = await ChangingHostAsync(database);

        ScriptRequest row = await ChangeAsync(fixture, "UPDATE item SET name = 'a\\' WHERE id = 1");

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Succeeded), row.Output);
        Assert.That(database.Items(), Is.EqualTo("1:a\\,2:second"));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RunAsync_ErrorTextWithRowContent_IsNotStoredSentOrLogged() {
        using QueryDatabase database = new(writes: true);
        Trigger(database, "RAISE EXCEPTION 'row % is closed', OLD.secret USING DETAIL = OLD.secret, CONSTRAINT = OLD.secret",
            "BEFORE UPDATE ON item FOR EACH ROW");
        using ScriptRequestFixture fixture = await ChangingHostAsync(database);

        ScriptRequest row = await ChangeAsync(fixture, "UPDATE item SET name = 'x' WHERE id = 1");

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Failed), row.Output);
        Assert.That(row.Output, Is.EqualTo("error P0001: the database refused the statement\nNothing changed."));
        Assert.That(await ToldAsync(fixture), Does.Not.Contain("hidden"));
        Assert.That(fixture.Logs.Messages.Where(message => message.Contains("event=script-request.query.refused")), Is.Not.Empty);
        Assert.That(fixture.Logs.Messages.Where(message => message.Contains("hidden")), Is.Empty);
        Assert.That(fixture.Logs.Entries.Where(entry => entry.Exception?.ToString().Contains("hidden") == true), Is.Empty);
    }

    [TestCase("UPDATE item SET id = 2 WHERE id = 1", "error 23505: the database refused the statement (table item, constraint item_pkey)"),
     Parallelizable, Category("Unit")]
    [TestCase("UPDATE item SET id = 'one'", "error 22P02: the database refused the statement")]
    [TestCase("UPDATE hidden SET id = 1", "error 42501: the database refused the statement")]
    public async Task RunAsync_StatementTheDatabaseRefuses_TellsCodeAndNamesOnly(string statement, string said) {
        using QueryDatabase database = new(writes: true);
        database.Execute("CREATE TABLE hidden (id int)");
        using ScriptRequestFixture fixture = await ChangingHostAsync(database);

        ScriptRequest row = await ChangeAsync(fixture, statement);

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Failed), row.Output);
        Assert.That(row.Output, Is.EqualTo(said + "\nNothing changed."));
        Assert.That(database.Items(), Is.EqualTo(Unchanged));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RunAsync_DeferredForeignKeyBroken_FailsBeforeTheCommit() {
        using QueryDatabase database = new(writes: true);
        Related(database, "CREATE TABLE other (item int CONSTRAINT other_item REFERENCES item (id) DEFERRABLE INITIALLY DEFERRED); " +
                          "INSERT INTO other VALUES (1)");
        using ScriptRequestFixture fixture = await ChangingHostAsync(database);

        ScriptRequest row = await ChangeAsync(fixture, "DELETE FROM item WHERE id = 1");

        Assert.That(row.Output, Is.EqualTo("error 23503: the database refused the statement (table other, constraint other_item)\nNothing changed."));
        Assert.That(database.Items(), Is.EqualTo(Unchanged));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RunAsync_CommitAnsweredWithARefusal_IsFailed() {
        using QueryDatabase database = new(writes: true);
        AtCommit(database, "SELECT 1/(n - n) FROM generate_series(1, 2) n");
        using ScriptRequestFixture fixture = await ChangingHostAsync(database);

        ScriptRequest row = await ChangeAsync(fixture, "UPDATE item SET name = 'x' WHERE id = 1");

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Failed), row.Output);
        Assert.That(row.Output, Is.EqualTo("error 22012: the database refused the statement\nNothing changed."));
        Assert.That(database.Items(), Is.EqualTo(Unchanged));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RunAsync_CommitWhichEndsTheSessionInsteadOfAnAnswer_IsUnknown() {
        using QueryDatabase database = new(writes: true);
        AtCommit(database, "SELECT pg_terminate_backend(pg_backend_pid())");
        using ScriptRequestFixture fixture = await ChangingHostAsync(database);

        ScriptRequest row = await ChangeAsync(fixture, "UPDATE item SET name = 'x' WHERE id = 1");

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Unknown), row.Output);
        Assert.That(row.Output, Is.EqualTo("The commit was sent and no answer came. The change may or may not have happened."));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RunAsync_CommitWithoutAnswer_IsUnknown() {
        using QueryDatabase database = new(writes: true);
        AtCommit(database, "SELECT pg_sleep(3)");
        Dictionary<string, string?> settings = database.Settings("change");
        using QueryProxy proxy = new(settings);
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(settings: settings);
        ScriptRequestDetails request = await ReleasedAsync(fixture, "UPDATE item SET name = 'x' WHERE id = 1");
        await UntilAsync(() => database.Sleeping() == 1);

        proxy.Dispose();
        ScriptRequest row = await ScriptQueryRequests.EndedAsync(fixture, request.Id);

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Unknown), row.Output);
        Assert.That(await ToldAsync(fixture), Is.EqualTo(
            $"Script request {row.Id} was released.\nState: unknown\nLook at the target before asking again.\n" +
            $"Page: /script-requests/{row.Id}"));
        await UntilAsync(() => database.Sessions() == 0);
        Assert.That(database.Items(), Is.EqualTo("1:x,2:second"));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RunAsync_CommitTakingLongerThanTheTimeLimit_IsCancelledAndFails() {
        using QueryDatabase database = new(writes: true);
        AtCommit(database, "SELECT pg_sleep(60)");
        using ScriptRequestFixture fixture = await ChangingHostAsync(database, new QueryLimits { Run = TimeSpan.FromSeconds(3) });
        ScriptRequestDetails request = await ReleasedAsync(fixture, "UPDATE item SET name = 'x' WHERE id = 1");
        await UntilAsync(() => database.Sleeping() == 1);

        ScriptRequest row = await ScriptQueryRequests.EndedAsync(fixture, request.Id);

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Failed), row.Output);
        Assert.That(row.Output, Is.EqualTo("error 57014: the time limit ended the statement\nNothing changed."));
        Assert.That(database.Items(), Is.EqualTo(Unchanged));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RunAsync_ChangeUnderTheShippedLimits_GivesTheServerTheRunAndCloseTimeForTheTransaction() {
        using QueryDatabase database = new(writes: true);
        Trigger(database, "IF current_setting('statement_timeout') <> '1min' OR current_setting('transaction_timeout') <> '65s' " +
                          "THEN RAISE EXCEPTION 'other limits'; END IF");
        using ScriptRequestFixture fixture = await ChangingHostAsync(database);

        ScriptRequest row = await ChangeAsync(fixture, "UPDATE item SET name = 'x' WHERE id = 1");

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Succeeded), row.Output);
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RunAsync_CancelOfASlowCommitArrivingLate_IsFailed() {
        using QueryDatabase database = new(writes: true);
        AtCommit(database, "SELECT pg_sleep(60)");
        Dictionary<string, string?> settings = database.Settings("change");
        using QueryProxy proxy = new(settings, later: TimeSpan.FromSeconds(1));
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(settings: settings,
            queryLimits: new QueryLimits { Run = TimeSpan.FromSeconds(3) });
        ScriptRequestDetails request = await ReleasedAsync(fixture, "UPDATE item SET name = 'x' WHERE id = 1");
        await UntilAsync(() => database.Sleeping() == 1);

        ScriptRequest row = await ScriptQueryRequests.EndedAsync(fixture, request.Id);

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Failed), row.Output);
        Assert.That(row.Output, Is.EqualTo("error 57014: the time limit ended the statement\nNothing changed."));
        Assert.That(database.Items(), Is.EqualTo(Unchanged));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RunAsync_CancelOfASlowCommitNeverArriving_IsUnknownAndTheServerEndsIt() {
        using QueryDatabase database = new(writes: true);
        AtCommit(database, "SELECT pg_sleep(60)");
        Dictionary<string, string?> settings = database.Settings("change");
        using QueryProxy proxy = new(settings, later: Timeout.InfiniteTimeSpan);
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(settings: settings,
            queryLimits: new QueryLimits { Run = TimeSpan.FromSeconds(3), Close = TimeSpan.FromSeconds(1) });
        ScriptRequestDetails request = await ReleasedAsync(fixture, "UPDATE item SET name = 'x' WHERE id = 1");
        await UntilAsync(() => database.Sleeping() == 1);

        ScriptRequest row = await ScriptQueryRequests.EndedAsync(fixture, request.Id);

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Unknown), row.Output);
        await UntilAsync(() => database.Sleeping() == 0);
        Assert.That(database.Items(), Is.EqualTo(Unchanged));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RunAsync_StatementTakingLongerThanTheTimeLimit_FailsAndChangesNothing() {
        using QueryDatabase database = new(writes: true);
        Trigger(database, "PERFORM pg_sleep(60)", "BEFORE UPDATE ON item FOR EACH ROW");
        using ScriptRequestFixture fixture = await ChangingHostAsync(database, new QueryLimits { Run = TimeSpan.FromSeconds(2) });

        ScriptRequest row = await ChangeAsync(fixture, "UPDATE item SET name = 'x' WHERE id = 1");

        Assert.That(row.Output, Is.EqualTo("error 57014: the time limit ended the statement\nNothing changed."));
        Assert.That(database.Items(), Is.EqualTo(Unchanged));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task StopAsync_BeforeTheCommit_ChangesNothing() {
        using QueryDatabase database = new(writes: true);
        Trigger(database, "PERFORM pg_sleep(60)", "BEFORE UPDATE ON item FOR EACH ROW");
        using ScriptRequestFixture fixture = await ChangingHostAsync(database);
        ScriptRequestDetails request = await ReleasedAsync(fixture, "UPDATE item SET name = 'x' WHERE id = 1");
        await UntilAsync(() => database.Sleeping() == 1);

        await fixture.StopAsync();

        ScriptRequest row = await fixture.RowAsync(request.Id);
        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Failed), row.Output);
        Assert.That(row.Output, Is.EqualTo("error 57014: DiVoid stopped and ended the statement\nNothing changed."));
        await UntilAsync(() => database.Sessions() == 0);
        Assert.That(database.Items(), Is.EqualTo(Unchanged));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RunAsync_LockedRow_StopsWaitingAtTheLockLimit() {
        using QueryDatabase database = new(writes: true);
        using ScriptRequestFixture fixture = await ChangingHostAsync(database, new QueryLimits { LockWait = TimeSpan.FromSeconds(1) });
        await using NpgsqlConnection holder = new(database.ConnectionString);
        await holder.OpenAsync();
        await using NpgsqlTransaction held = await holder.BeginTransactionAsync();
        await using (NpgsqlCommand take = new("SELECT * FROM item WHERE id = 1 FOR UPDATE", holder, held))
            await take.ExecuteNonQueryAsync();

        ScriptRequest row = await ChangeAsync(fixture, "UPDATE item SET name = 'x' WHERE id = 1");

        Assert.That(row.Output, Does.StartWith("error 55P03: ").And.EndsWith("\nNothing changed."));
    }
}
