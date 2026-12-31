using System.Diagnostics;
using System.Net;
using Backend.Models.ScriptRequests;
using Backend.tests.Fixtures;
using Npgsql;
using Pooshit.Json;

namespace Backend.tests.Tests;

/// <summary>A query from its Yes to its result, against a real PostgreSQL.</summary>
[TestFixture, Parallelizable]
public sealed class ScriptQueryRunTests {
    static Task<ScriptRequestFixture> HostAsync(QueryDatabase database, QueryLimits? limits = null, bool onPostgres = false) =>
        ScriptRequestFixture.CreateAsync(onPostgres, settings: database.Settings(), queryLimits: limits);

    static async Task<ScriptRequest> ReadAsync(ScriptRequestFixture fixture, string query) {
        ScriptRequestDetails request = await ScriptQueryRequests.WaitingAsync(fixture, query);
        (HttpStatusCode status, string body) = await ScriptQueryRequests.YesAsync(fixture, request.Id, request.Checksum);
        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
        return await ScriptQueryRequests.EndedAsync(fixture, request.Id);
    }

    static async Task<string> ToldAsync(ScriptRequestFixture fixture) => (await fixture.MessagesAsync()).Single().Body;

    static async Task UntilAsync(Func<bool> reached) {
        for (int attempt = 0; attempt < 250; attempt++) {
            if (reached())
                return;
            await Task.Delay(20);
        }

        Assert.Fail("The awaited state was not reached.");
    }

    [TestCase(false), Parallelizable, Category("Unit")]
    [TestCase(true)]
    public async Task ApproveAsync_ReadingQuery_StoresColumnNamesAndOneLineOfJsonPerRow(bool postgres) {
        using QueryDatabase database = new();
        using ScriptRequestFixture fixture = await HostAsync(database, onPostgres: postgres);

        ScriptRequest row = await ReadAsync(fixture,
            "SELECT id, name, id > 1 AS later, 12345678901234567890.50 AS amount, CAST('NaN' AS float8) AS odd, NULL AS nothing, " +
            "E'a \"b\"\\n\\\\c \\u00e4' AS text, TIMESTAMPTZ '2026-01-02 03:04:05+01' AS at FROM item ORDER BY id;");

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Succeeded), row.Output);
        string[] lines = row.Output.Split('\n');
        Assert.That(lines, Has.Length.EqualTo(3));
        Assert.That(lines[0], Is.EqualTo("[\"id\",\"name\",\"later\",\"amount\",\"odd\",\"nothing\",\"text\",\"at\"]"));
        Assert.That(lines[1], Is.EqualTo(
            "[1,\"first\",false,12345678901234567890.50,\"NaN\",null,\"a \\\"b\\\"\\n\\\\c \u00e4\",\"2026-01-02 02:04:05+00\"]"));
        Assert.That(lines[2], Does.StartWith("[2,\"second\",true,"));
        Assert.That(row.ExitCode, Is.Null);
        Assert.That(await ToldAsync(fixture), Is.EqualTo(
            $"Script request {row.Id} (db) was released.\nState: succeeded\nRows: 2\nPage: /script-requests/{row.Id}"));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task ApproveAsync_ReadingQuery_RunsEncryptedReadOnlyWithTheStatedLimits() {
        using QueryDatabase database = new();
        using ScriptRequestFixture fixture = await HostAsync(database);

        ScriptRequest row = await ReadAsync(fixture,
            "SELECT ssl, current_setting('transaction_read_only'), current_setting('statement_timeout'), " +
            "current_setting('lock_timeout'), current_setting('transaction_timeout') FROM pg_stat_ssl WHERE pid = pg_backend_pid()");

        Assert.That(row.Output.Split('\n').Last(), Is.EqualTo("[true,\"on\",\"1min\",\"10s\",\"1min\"]"), row.Output);
    }

    [TestCase("standard_conforming_strings = off", "SELECT 'a\\', ' AS b'",
        "[\"?column?\",\"?column?\"]\n[\"a\\\\\",\" AS b\"]"), Parallelizable, Category("Unit")]
    [TestCase("backslash_quote = off", "SELECT E'a\\'b' AS v", "[\"v\"]\n[\"a'b\"]")]
    public async Task ApproveAsync_ReadingQuery_ReadsTextValuesTheSameWhateverTheLoginSets(string setting, string query, string expected) {
        using QueryDatabase database = new();
        Dictionary<string, string?> settings = database.Settings();
        database.Execute($"ALTER ROLE {settings["Scripts:Access:db:User"]} SET {setting}");
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(settings: settings);

        ScriptRequest row = await ReadAsync(fixture, query);

        Assert.That(row.Output, Is.EqualTo(expected));
    }

    [TestCase("SELECT bump()", "25006"), Parallelizable, Category("Unit")]
    [TestCase("SELECT unlock()", "25001")]
    [TestCase("SELECT set_config('transaction_read_only', 'off', true), bump()", "25001")]
    [TestCase("WITH gone AS (DELETE FROM item RETURNING id) SELECT * FROM gone", "0A000")]
    [TestCase("SELECT nextval('item_ids')", "25006")]
    [TestCase("SELECT * FROM item FOR UPDATE", "25006")]
    [TestCase("SELECT * INTO copied FROM item", "42601")]
    public async Task ApproveAsync_ReadingQueryCannotChangeAnything_FailsForALoginWhichCouldWrite(string query, string code) {
        using QueryDatabase database = new(writes: true);
        using ScriptRequestFixture fixture = await HostAsync(database);

        ScriptRequest row = await ReadAsync(fixture, query);

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Failed), row.Output);
        Assert.That(row.Output, Does.StartWith($"error {code}: "));
        Assert.That(database.Items(), Is.EqualTo("1:first,2:second"));
        Assert.That(database.Scalar<bool>("SELECT is_called FROM item_ids"), Is.False);
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task ApproveAsync_ReadingQueryCannotChangeAnything_SendsNoNotification() {
        using QueryDatabase database = new(writes: true);
        using ScriptRequestFixture fixture = await HostAsync(database);
        await using NpgsqlConnection listener = new(database.ConnectionString);
        await listener.OpenAsync();
        await using (NpgsqlCommand listen = new("LISTEN told", listener))
            await listen.ExecuteNonQueryAsync();

        ScriptRequest row = await ReadAsync(fixture, "SELECT pg_notify('told', 'by the query')");
        bool byTheQuery = await listener.WaitAsync(TimeSpan.FromSeconds(1));
        database.Execute("NOTIFY told");
        bool byTheControl = await listener.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Succeeded), row.Output);
        Assert.That(byTheControl, Is.True);
        Assert.That(byTheQuery, Is.False);
    }

    [TestCase("SELECT 1; UPDATE item SET name = 'changed'"), Parallelizable, Category("Unit")]
    [TestCase("SELECT 1; COMMIT; UPDATE item SET name = 'changed'")]
    [TestCase("SELECT 1; COMMIT")]
    public async Task ApproveAsync_SecondStatementIsRefusedByTheServer_AndChangesNothing(string query) {
        using QueryDatabase database = new(writes: true);
        using ScriptRequestFixture fixture = await HostAsync(database);

        ScriptRequest row = await ReadAsync(fixture, query);

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Failed), row.Output);
        Assert.That(row.Output, Does.StartWith("error 42601: "));
        Assert.That(database.Items(), Is.EqualTo("1:first,2:second"));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task ApproveAsync_SemicolonAtTheEndOrInAText_IsOneStatement() {
        using QueryDatabase database = new();
        using ScriptRequestFixture fixture = await HostAsync(database);

        ScriptRequest row = await ReadAsync(fixture, "SELECT ';COMMIT' AS a, ':b @c' AS d;");

        Assert.That(row.Output, Is.EqualTo("[\"a\",\"d\"]\n[\";COMMIT\",\":b @c\"]"));
    }

    [TestCase("SELECT secret FROM item"), Parallelizable, Category("Unit")]
    [TestCase("SELECT id FROM item WHERE secret = 'hidden-one'")]
    [TestCase("SELECT * FROM item")]
    [TestCase("WITH every AS (SELECT item FROM item) SELECT count(*) FROM every")]
    public async Task ApproveAsync_ColumnWithoutRightFailsTheQuery_WithoutAResult(string query) {
        using QueryDatabase database = new();
        using ScriptRequestFixture fixture = await HostAsync(database);

        ScriptRequest row = await ReadAsync(fixture, query);

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Failed), row.Output);
        Assert.That(row.Output, Is.EqualTo(
            "error 42501: permission denied for table item\nRights to read are given per column: name only columns the login may " +
            "read. SELECT * and a whole row fail when one column is not granted."));
    }

    [TestCase("SELECT id FROM item_view", "view item_view", true), Parallelizable, Category("Unit")]
    [TestCase("SELECT id FROM item_copy", "materialized view item_copy", true)]
    [TestCase("SELECT pg_read_file('x')", "function pg_read_file", false)]
    public async Task ApproveAsync_RightMissing_NamesTheColumnsOnlyForATableOrView(string query, string what, bool columns) {
        using QueryDatabase database = new();
        using ScriptRequestFixture fixture = await HostAsync(database);

        ScriptRequest row = await ReadAsync(fixture, query);

        Assert.That(row.Output, Does.StartWith($"error 42501: permission denied for {what}"));
        Assert.That(row.Output.Contains("Rights to read are given per column"), Is.EqualTo(columns), row.Output);
    }

    [TestCase(200, 200, false), Parallelizable, Category("Unit")]
    [TestCase(201, 200, true)]
    [TestCase(100000, 200, true)]
    public async Task ApproveAsync_ResultStopsAtRowAndSizeLimit_KeepsTheFirstRows(int asked, int kept, bool cut) {
        using QueryDatabase database = new();
        using ScriptRequestFixture fixture = await HostAsync(database);

        ScriptRequest row = await ReadAsync(fixture, $"SELECT generate_series(1, {asked}) AS n");

        string[] expected = Enumerable.Range(1, kept).Select(n => $"[{n}]").Prepend("[\"n\"]")
            .Concat(cut ? [$"cut after {kept} rows"] : Array.Empty<string>()).ToArray();
        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Succeeded), row.Output);
        Assert.That(row.Output.Split('\n'), Is.EqualTo(expected));
        Assert.That(await ToldAsync(fixture), Does.Contain($"\nRows: {kept}\n" + (cut ? "Cut: yes\n" : "Page: ")));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task ApproveAsync_ResultStopsAtRowAndSizeLimit_HoldsNoMoreThanThirtyTwoKilobytes() {
        using QueryDatabase database = new();
        using ScriptRequestFixture fixture = await HostAsync(database);

        ScriptRequest row = await ReadAsync(fixture, "SELECT repeat('\u00e4', 500) AS wide FROM generate_series(1, 100)");

        string[] lines = row.Output.Split('\n');
        int length = System.Text.Encoding.UTF8.GetByteCount(string.Join('\n', lines.SkipLast(1)));
        Assert.That(lines.Last(), Is.EqualTo("cut after 32 rows"));
        Assert.That(lines, Has.Length.EqualTo(34));
        Assert.That(length, Is.LessThanOrEqualTo(32 * 1024).And.GreaterThan(32 * 1024 - 1005));
    }

    [TestCase(25, "[\"a\",\"b\"]\n[\"xxxx\",\"yyyy\"]"), Parallelizable, Category("Unit")]
    [TestCase(9, "[\"a\",\"b\"]\ncut after 0 rows")]
    [TestCase(24, "[\"a\",\"b\"]\ncut after 0 rows")]
    [TestCase(8, "cut after 0 rows")]
    public async Task ApproveAsync_ResultStopsAtRowAndSizeLimit_CountsTheLineAsAWhole(int bytes, string expected) {
        using QueryDatabase database = new();
        using ScriptRequestFixture fixture = await HostAsync(database, new QueryLimits { Bytes = bytes });

        ScriptRequest row = await ReadAsync(fixture, "SELECT 'xxxx' AS a, 'yyyy' AS b");

        Assert.That(row.Output, Is.EqualTo(expected));
    }

    [TestCase("SELECT pg_sleep(60)"), Parallelizable, Category("Unit")]
    [TestCase("SELECT set_config('statement_timeout', '0', true), pg_sleep(60)")]
    public async Task ApproveAsync_TimeLimitEndsTheQueryOnTheServer_AndFails(string query) {
        using QueryDatabase database = new();
        using ScriptRequestFixture fixture = await HostAsync(database, new QueryLimits { Run = TimeSpan.FromSeconds(2) });
        ScriptRequestDetails request = await ScriptQueryRequests.WaitingAsync(fixture, query);
        await ScriptQueryRequests.YesAsync(fixture, request.Id, request.Checksum);
        await UntilAsync(() => database.Sleeping() == 1);

        ScriptRequest row = await ScriptQueryRequests.EndedAsync(fixture, request.Id);

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Failed), row.Output);
        Assert.That(row.Output, Does.StartWith("error 57014: "));
        await UntilAsync(() => database.Sessions() == 0);
        Assert.That(await ToldAsync(fixture), Does.Contain("\nState: failed\nError: 57014\n"));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task ApproveAsync_TimeLimitCoversAllRowsTogether_AndFails() {
        using QueryDatabase database = new();
        using ScriptRequestFixture fixture = await HostAsync(database, new QueryLimits { Run = TimeSpan.FromSeconds(3) });

        ScriptRequest row = await ReadAsync(fixture, "SELECT n, pg_sleep(0.5) FROM generate_series(1, 40) n");

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Failed), row.Output);
        Assert.That(row.Output, Is.EqualTo("error 57014: the time limit ended the query"));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task ApproveAsync_ConnectionStallsAfterTheLastWantedByte_KeepsTheResultAndEndsTheRun() {
        using QueryDatabase database = new();
        Dictionary<string, string?> settings = database.Settings();
        using QueryProxy proxy = new(settings, answered: 5_000_000);
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(settings: settings,
            queryLimits: new QueryLimits { Close = TimeSpan.FromSeconds(1) });

        ScriptRequest row = await ReadAsync(fixture, "SELECT repeat('x', 200000000) AS big");

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Succeeded), row.Output);
        Assert.That(row.Output, Is.EqualTo("[\"big\"]\ncut after 0 rows"));
        Assert.That(fixture.Logs.Entries.Where(entry => entry.Exception != null &&
            entry.Fields.Values.Any(value => value is string text && text.Contains("event=script-request.query.close.failed"))), Is.Not.Empty);
        await UntilAsync(() => database.Sessions() == 0);
        proxy.Mend();
        Assert.That((await ReadAsync(fixture, "SELECT 2 AS two")).Output, Is.EqualTo("[\"two\"]\n[2]"));
    }

    [TestCase(2_300), Parallelizable, Category("Unit")]
    [TestCase(10_000)]
    public async Task ApproveAsync_EveryConnectionStalls_EndsWithinTheTimeLimitAndTheTimeToClose(int answered) {
        using QueryDatabase database = new();
        Dictionary<string, string?> settings = database.Settings();
        using QueryProxy proxy = new(settings, answered: answered);
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(settings: settings,
            queryLimits: new QueryLimits { Run = TimeSpan.FromSeconds(2), Close = TimeSpan.FromSeconds(1) });
        Stopwatch watch = Stopwatch.StartNew();

        ScriptRequest row = await ReadAsync(fixture, "SELECT repeat('x', 20000) AS wide");

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Failed), row.Output);
        Assert.That(row.Output, Is.EqualTo("error 57014: the time limit ended the query"));
        Assert.That(watch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(10)));
        await UntilAsync(() => database.Sessions() == 0);
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task StopAsync_EveryConnectionStalls_EndsWithinTheTimeToClose() {
        using QueryDatabase database = new();
        Dictionary<string, string?> settings = database.Settings();
        using QueryProxy proxy = new(settings, answered: 10_000);
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(settings: settings,
            queryLimits: new QueryLimits { Close = TimeSpan.FromSeconds(1) });
        ScriptRequestDetails request = await ScriptQueryRequests.WaitingAsync(fixture, "SELECT repeat('x', 20000) AS wide");
        await ScriptQueryRequests.YesAsync(fixture, request.Id, request.Checksum);
        await UntilAsync(() => proxy.Stalled);
        await Task.Delay(500);
        Stopwatch watch = Stopwatch.StartNew();

        await fixture.StopAsync();

        Assert.That(watch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(10)));
        ScriptRequest row = await fixture.RowAsync(request.Id);
        Assert.That(row.Output, Is.EqualTo("error 57014: DiVoid stopped and ended the query"));
        await UntilAsync(() => database.Sessions() == 0);
    }

    [TestCase(false), Parallelizable, Category("Unit")]
    [TestCase(true)]
    public async Task ApproveAsync_ConnectionStallsBeforeTheAnswer_FailsAtTheTimeLimitAndLeavesNoSession(bool serverHearsNothing) {
        using QueryDatabase database = new();
        Dictionary<string, string?> settings = database.Settings();
        using QueryProxy proxy = new(settings, answered: 10_000, keeps: serverHearsNothing);
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(settings: settings,
            queryLimits: new QueryLimits { Run = TimeSpan.FromSeconds(3), Close = TimeSpan.FromSeconds(1) });

        ScriptRequestDetails request = await ScriptQueryRequests.WaitingAsync(fixture, "SELECT repeat('x', 20000) AS wide");
        await ScriptQueryRequests.YesAsync(fixture, request.Id, request.Checksum);
        await UntilAsync(() => database.InTransaction() == 1);
        ScriptRequest row = await ScriptQueryRequests.EndedAsync(fixture, request.Id);

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Failed), row.Output);
        Assert.That(row.Output, Is.EqualTo("error 57014: the time limit ended the query"));
        await UntilAsync(() => database.Sessions() == 0);
    }

    [TestCase(3, new byte[0]), Parallelizable, Category("Unit")]
    [TestCase(5, new byte[] { 1, 2, 3, 4 })]
    [TestCase(0, new byte[0])]
    public async Task ApproveAsync_ServerAsksForNoScramLogin_IsSentNeitherPasswordNorStatement(int method, byte[] salt) {
        using QueryServerStandIn server = new(method, salt);
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(settings: QueryDatabase.Settings(
            IPAddress.Loopback.ToString(), server.Port, "asked", "reader", "clear-secret"));

        ScriptRequest row = await ReadAsync(fixture, "SELECT 1");

        Assert.That(await server.Answer, Is.Empty);
        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Failed), row.Output);
        Assert.That(row.Output, Is.EqualTo("DiVoid got no result from the database"));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task ApproveAsync_ServerWithoutTls_IsNotAskedAnything() {
        using QueryDatabase database = new();
        Dictionary<string, string?> settings = database.Settings();
        using QueryProxy proxy = new(settings, tls: false);
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(settings: settings);

        ScriptRequest row = await ReadAsync(fixture, "SELECT 1");

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Failed), row.Output);
        Assert.That(row.Output, Is.EqualTo("DiVoid got no result from the database"));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task StopAsync_DuringAQuery_CancelsItOnTheServerAndFails() {
        using QueryDatabase database = new();
        using ScriptRequestFixture fixture = await HostAsync(database);
        ScriptRequestDetails request = await ScriptQueryRequests.WaitingAsync(fixture, "SELECT pg_sleep(60)");
        await ScriptQueryRequests.YesAsync(fixture, request.Id, request.Checksum);
        await UntilAsync(() => database.Sleeping() == 1);

        await fixture.StopAsync();

        ScriptRequest row = await fixture.RowAsync(request.Id);
        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Failed));
        Assert.That(row.Output, Is.EqualTo("error 57014: DiVoid stopped and ended the query"));
        await UntilAsync(() => database.Sessions() == 0);
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task ApproveAsync_LockedTable_StopsWaitingAtTheLockLimit() {
        using QueryDatabase database = new();
        using ScriptRequestFixture fixture = await HostAsync(database, new QueryLimits { LockWait = TimeSpan.FromSeconds(1) });
        await using NpgsqlConnection holder = new(database.ConnectionString);
        await holder.OpenAsync();
        await using NpgsqlTransaction held = await holder.BeginTransactionAsync();
        await using (NpgsqlCommand take = new("LOCK TABLE item IN ACCESS EXCLUSIVE MODE", holder, held))
            await take.ExecuteNonQueryAsync();

        ScriptRequest row = await ReadAsync(fixture, "SELECT id FROM item");

        Assert.That(row.Output, Does.StartWith("error 55P03: "));
        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Failed));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task ApproveAsync_MessageHoldsNoResultAndNoErrorText_ForARunWhichFails() {
        using QueryDatabase database = new(writes: true);
        using ScriptRequestFixture fixture = await HostAsync(database);

        ScriptRequest row = await ReadAsync(fixture, "SELECT CAST(secret AS int) FROM item");

        Assert.That(row.Output, Is.EqualTo("error 22P02: invalid input syntax for type integer: \"hidden-one\""));
        Assert.That(await ToldAsync(fixture), Is.EqualTo(
            $"Script request {row.Id} (db) was released.\nState: failed\nError: 22P02\nPage: /script-requests/{row.Id}"));
        Assert.That(fixture.Logs.Messages.Where(message => message.Contains("event=script-request.query.refused")), Is.Not.Empty);
        Assert.That(fixture.Logs.Messages.Where(message => message.Contains("hidden-one")), Is.Empty);
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task ApproveAsync_MessageHoldsNoResultAndNoErrorText_ForARunWhichSucceeds() {
        using QueryDatabase database = new();
        using ScriptRequestFixture fixture = await HostAsync(database);

        ScriptRequest row = await ReadAsync(fixture, "SELECT name FROM item WHERE id = 1");

        Assert.That(row.Output, Does.Contain("first"));
        Assert.That(await ToldAsync(fixture), Does.Not.Contain("first").And.Not.Contain("name"));
        Assert.That(fixture.Logs.Messages.Where(message => message.Contains("first")), Is.Empty);
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task ApproveAsync_LongError_IsCutAtFiveHundredCharacters() {
        using QueryDatabase database = new();
        using ScriptRequestFixture fixture = await HostAsync(database);

        ScriptRequest row = await ReadAsync(fixture, "SELECT CAST(repeat('y', 2000) AS int)");

        Assert.That(row.Output, Does.StartWith("error 22P02: ").And.EndsWith("yyy"));
        Assert.That(row.Output, Has.Length.EqualTo(500));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task ApproveAsync_LongError_IsNotCutInsideACharacterOfTwoUnits() {
        using QueryDatabase database = new();
        using ScriptRequestFixture fixture = await HostAsync(database);

        ScriptRequest row = await ReadAsync(fixture, "SELECT CAST(repeat(chr(128512), 1000) AS int)");

        Assert.That(row.Output, Has.Length.EqualTo(499));
        Assert.That(row.Output, Does.EndWith(char.ConvertFromUtf32(128512)));
    }
}
