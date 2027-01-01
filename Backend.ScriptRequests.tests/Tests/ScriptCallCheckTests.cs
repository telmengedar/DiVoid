using System.Net;
using Backend.Models.ScriptRequests;
using Backend.Services.ScriptRequests;
using Backend.tests.Fixtures;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using static Backend.tests.Fixtures.ScriptQueryRequests;

namespace Backend.tests.Tests;

/// <summary>Which functions a reading query or changing statement may call, as a real PostgreSQL resolves them.</summary>
[TestFixture, Parallelizable]
public sealed class ScriptCallCheckTests {
    const string Unchanged = "1:first,2:second";
    const string Refusal = "DiVoid did not run the statement: it calls functions which are not allowed: ";
    const string Unchecked = "DiVoid cannot check statements on this database";
    const string Sleep = "pg_catalog.pg_sleep(0)";
    const string Plus = "1 OPERATOR(pg_catalog.+) 1";
    const string Count = "pg_catalog.count(*)";
    const string Window = "pg_catalog.row_number() OVER ()";

    static async Task<ScriptOutcome?> CheckAsync(QueryDatabase database, string statement, CancellationToken ct = default) {
        await using NpgsqlConnection connection = new(database.ConnectionString);
        await connection.OpenAsync(ct);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct);
        ScriptOutcome outcome = await ScriptCallCheck.RefuseAsync(1, transaction, statement, false, NullLogger.Instance, ct);
        if (outcome == null) {
            await using NpgsqlCommand left = new(
                "SELECT count(*) FROM pg_proc WHERE proname IN ('divoid_probe', 'divoid_statement')", connection, transaction);
            Assert.That(await left.ExecuteScalarAsync(ct), Is.Zero);
        }

        return outcome;
    }

    static async Task<ScriptRequest> ReadAsync(ScriptRequestFixture fixture, string query) {
        ScriptRequestDetails request = await WaitingAsync(fixture, query);
        (HttpStatusCode status, string body) = await YesAsync(fixture, request.Id, request.Checksum);
        Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body);
        return await EndedAsync(fixture, request.Id);
    }

    static (LogLevel Level, Exception? Exception, IReadOnlyDictionary<string, object?> Fields) UncheckedLog(
        ScriptRequestFixture fixture, long id, string kind = "change") =>
        fixture.Logs.Entries.Single(entry => entry.Fields.GetValueOrDefault("{OriginalFormat}") is string format &&
                                             format.StartsWith($"event=script-request.{kind}.unchecked") &&
                                             Equals(entry.Fields["Id"], id));

    static void OwnFunctions(QueryDatabase database) => database.Execute(
        "CREATE FUNCTION own(int) RETURNS int LANGUAGE sql IMMUTABLE AS 'SELECT 1'; " +
        "CREATE FUNCTION own_row(item) RETURNS int LANGUAGE sql IMMUTABLE AS 'SELECT 1'; " +
        "CREATE AGGREGATE own_sum(int) (sfunc = int4pl, stype = int); " +
        "CREATE FUNCTION odd(int, int) RETURNS bool LANGUAGE sql VOLATILE AS 'SELECT true'; " +
        "CREATE OPERATOR === (leftarg = int, rightarg = int, procedure = odd); " +
        "CREATE TYPE mood AS ENUM ('a'); " +
        "CREATE FUNCTION mood_of(int) RETURNS mood LANGUAGE sql IMMUTABLE AS $$ SELECT 'a'::mood $$; " +
        "CREATE CAST (int AS mood) WITH FUNCTION mood_of(int)");

    [TestCase("UPDATE item SET id = own(1)", "own"), Parallelizable, Category("Unit")]
    [TestCase("UPDATE item SET id = public.\"own\"(1)", "own")]
    [TestCase("UPDATE item SET id = U&\"o\\0077n\"(1)", "own")]
    [TestCase("UPDATE item SET id = (1).own", "own")]
    [TestCase("UPDATE item SET name = name WHERE (id).own = 1", "own")]
    [TestCase("UPDATE item SET id = item.own_row", "own_row")]
    [TestCase("UPDATE item SET id = (SELECT own(2))", "own")]
    [TestCase("UPDATE item SET id = a.id FROM item a JOIN item b ON own(a.id) = b.id", "own")]
    [TestCase("DELETE FROM item USING item other WHERE own(other.id) = item.id", "own")]
    [TestCase("INSERT INTO item (id) VALUES (1) ON CONFLICT (id) DO UPDATE SET id = own(excluded.id)", "own")]
    [TestCase("UPDATE item SET id = (SELECT own_sum(id) FROM item)", "own_sum")]
    [TestCase("UPDATE item SET id = (SELECT own_sum(id) OVER () FROM item LIMIT 1)", "own_sum")]
    [TestCase("UPDATE item SET id = 1 WHERE id === 1", "odd")]
    [TestCase("UPDATE item SET name = 1::mood", "mood_of")]
    public async Task RefuseAsync_FunctionWhichIsNotBuiltInInAnySpelling_IsNamed(string statement, string named) {
        using QueryDatabase database = new(writes: true);
        OwnFunctions(database);

        ScriptOutcome? outcome = await CheckAsync(database, statement);

        Assert.That(outcome?.Output, Is.EqualTo($"{Refusal}{named} (not built in)\nNothing changed."));
    }

    [TestCase("UPDATE item SET name = lower(trim(coalesce(name, chr(65), format('%s', now()))))"), Parallelizable, Category("Unit")]
    [TestCase("UPDATE item SET name = jsonb_set('{}'::jsonb, '{a}', to_jsonb(round(random()::numeric, 2)))::text")]
    [TestCase("UPDATE item SET name = gen_random_uuid()::text || clock_timestamp() || CURRENT_TIMESTAMP")]
    [TestCase("UPDATE item SET id = (SELECT count(*) FROM item) + (SELECT row_number() OVER () FROM item LIMIT 1)")]
    [TestCase("UPDATE item SET id = CAST(name AS int) FROM generate_series(1, 2) n WHERE item.id = ANY (ARRAY[n])")]
    [TestCase("UPDATE item SET id = 1 WHERE id ==== 1")]
    [TestCase("UPDATE item SET name = table_to_xmlschema('item'::regclass, true, false, '')::text")]
    public async Task RefuseAsync_HarmlessBuiltInsAndStableOperators_AreAllowed(string statement) {
        using QueryDatabase database = new(writes: true);
        database.Execute("CREATE FUNCTION even(int, int) RETURNS bool LANGUAGE sql IMMUTABLE AS 'SELECT true'; " +
                         "CREATE OPERATOR ==== (leftarg = int, rightarg = int, procedure = even)");

        ScriptOutcome? outcome = await CheckAsync(database, statement);

        Assert.That(outcome, Is.Null);
    }

    [TestCase("table_to_xml", "to_regclass((SELECT name FROM item WHERE id = 2)), true, false, ''"), Parallelizable, Category("Unit")]
    [TestCase("table_to_xml_and_xmlschema", "'item'::regclass, true, false, ''")]
    [TestCase("schema_to_xml", "'public', true, false, ''")]
    [TestCase("schema_to_xml_and_xmlschema", "'public', true, false, ''")]
    [TestCase("database_to_xml", "true, false, ''")]
    [TestCase("database_to_xml_and_xmlschema", "true, false, ''")]
    public async Task RefuseAsync_BuiltInCopyingTablesItDoesNotName_IsNamed(string function, string arguments) {
        using QueryDatabase database = new(writes: true);

        ScriptOutcome? outcome = await CheckAsync(database, $"UPDATE item SET name = {function}({arguments})::text WHERE id = 1");

        Assert.That(outcome?.Output, Is.EqualTo($"{Refusal}{function}\nNothing changed."));
    }

    [TestCase("table_to_xml", "'item'::regclass, true, false, ''"), Parallelizable, Category("Unit")]
    [TestCase("table_to_xml_and_xmlschema", "'item'::regclass, true, false, ''")]
    [TestCase("schema_to_xml", "'public', true, false, ''")]
    [TestCase("schema_to_xml_and_xmlschema", "'public', true, false, ''")]
    [TestCase("database_to_xml", "true, false, ''")]
    [TestCase("database_to_xml_and_xmlschema", "true, false, ''")]
    public async Task ApproveAsync_ReadingQueryCopyingTablesItDoesNotName_NamesIt(string function, string arguments) {
        using QueryDatabase database = new();
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(settings: database.Settings());

        ScriptRequest row = await ReadAsync(fixture, $"SELECT {function}({arguments})::text");

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Failed), row.Output);
        Assert.That(row.Output, Is.EqualTo($"DiVoid did not run the query: it calls functions which are not allowed: {function}"));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RefuseAsync_FunctionsReachingOutside_HaveNoEffect() {
        using QueryDatabase database = new(writes: true);
        await using NpgsqlConnection other = new(database.ConnectionString);
        await other.OpenAsync();
        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(30));

        ScriptOutcome? outcome = await CheckAsync(database,
            "UPDATE item SET name = setval('item_ids', 500)::text || " +
            $"pg_terminate_backend({other.ProcessID})::text || pg_sleep(3600)::text || " +
            "query_to_xml('SELECT nextval(''item_ids'')', true, false, '')::text", limit.Token);

        Assert.That(outcome?.Output,
            Is.EqualTo($"{Refusal}pg_sleep, pg_terminate_backend, query_to_xml, setval\nNothing changed."));
        Assert.That(database.Scalar<bool>("SELECT is_called FROM item_ids"), Is.False);
        await using NpgsqlCommand alive = new("SELECT 1", other);
        Assert.That(await alive.ExecuteScalarAsync(), Is.EqualTo(1));
    }

    [TestCase("public", "own"), Parallelizable, Category("Unit")]
    [TestCase("public", "lower")]
    [TestCase("public", "random")]
    [TestCase("public", "gen_random_uuid")]
    [TestCase("public", "clock_timestamp")]
    [TestCase("pg_catalog", "own")]
    public async Task RunAsync_OwnFunctionMarkedImmutable_IsRefusedWhateverItsNameOrSchema(string schema, string name) {
        using QueryDatabase database = new(writes: true);
        database.Execute($"CREATE FUNCTION {schema}.{name}(int, int, int) RETURNS text LANGUAGE sql IMMUTABLE " +
                         "AS $$ SELECT setval('item_ids', 500)::text $$");
        using ScriptRequestFixture fixture = await ChangingHostAsync(database);

        ScriptRequest row = await ChangeAsync(fixture, $"UPDATE item SET name = {name}(1, 2, 3) WHERE id = 1");

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Failed), row.Output);
        Assert.That(row.Output, Is.EqualTo($"{Refusal}{name} (not built in)\nNothing changed."));
        Assert.That(database.Scalar<bool>("SELECT is_called FROM item_ids"), Is.False);
        Assert.That(database.Items(), Is.EqualTo(Unchanged));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RefuseAsync_SameNameResolvedTwiceBesideAnAggregate_NamesEachOnceInOrder() {
        using QueryDatabase database = new(writes: true);
        database.Execute("CREATE FUNCTION own(int) RETURNS int LANGUAGE sql IMMUTABLE AS 'SELECT 1'; " +
                         "CREATE FUNCTION own(text) RETURNS int LANGUAGE sql VOLATILE AS 'SELECT 1'; " +
                         "CREATE AGGREGATE zeta(int) (sfunc = int4pl, stype = int)");

        ScriptOutcome? outcome = await CheckAsync(database,
            "UPDATE item SET id = own(1) + own('a'::text) + (SELECT zeta(id) FROM item)");

        Assert.That(outcome?.Output, Is.EqualTo($"{Refusal}own (not built in), zeta (not built in)\nNothing changed."));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RefuseAsync_OwnFunctionNamedLikeARefusedBuiltIn_NamesBothApart() {
        using QueryDatabase database = new(writes: true);
        database.Execute("CREATE FUNCTION public.pg_sleep(text) RETURNS int LANGUAGE sql IMMUTABLE AS 'SELECT 1'");

        ScriptOutcome? outcome = await CheckAsync(database, "UPDATE item SET name = pg_sleep('a'::text)::text || pg_sleep(0)::text");

        Assert.That(outcome?.Output, Is.EqualTo($"{Refusal}pg_sleep, pg_sleep (not built in)\nNothing changed."));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RefuseAsync_OwnFunctionWithAnotherSignatureThanTheBuiltIn_IsPickedUnlessTheBuiltInIsQualified() {
        using QueryDatabase database = new(writes: true);
        database.Execute("CREATE FUNCTION public.date_trunc(text, date) RETURNS date LANGUAGE sql IMMUTABLE AS 'SELECT $2'");

        ScriptOutcome? plain = await CheckAsync(database, "UPDATE item SET name = date_trunc('month', current_date)::text");
        ScriptOutcome? qualified = await CheckAsync(database,
            "UPDATE item SET name = pg_catalog.date_trunc('month', current_date)::text");

        Assert.That(plain?.Output, Is.EqualTo($"{Refusal}date_trunc (not built in)\nNothing changed."));
        Assert.That(qualified, Is.Null);
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RunAsync_RefusedStatement_NamesTheFunctionButNoValue() {
        using QueryDatabase database = new(writes: true);
        using ScriptRequestFixture fixture = await ChangingHostAsync(database);

        ScriptRequest row = await ChangeAsync(fixture,
            "UPDATE item SET name = 'hidden-value' WHERE pg_notify('hidden-channel', secret) IS NULL");

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Failed), row.Output);
        Assert.That(row.Output, Is.EqualTo($"{Refusal}pg_notify\nNothing changed."));
        Assert.That((await fixture.MessagesAsync()).Single().Body, Is.EqualTo(
            $"Script request {row.Id} was released.\nState: failed\nPage: /script-requests/{row.Id}"));
        Assert.That(fixture.Logs.Messages.Where(message => message.Contains($"event=script-request.change.call-refused id={row.Id}")),
            Is.Not.Empty);
        Assert.That(fixture.Logs.Messages.Where(message => message.Contains("hidden")), Is.Empty);
        Assert.That(database.Items(), Is.EqualTo(Unchanged));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RunAsync_MoreThanFiveRefusedFunctions_NamesFive() {
        using QueryDatabase database = new(writes: true);
        using ScriptRequestFixture fixture = await ChangingHostAsync(database);

        ScriptRequest row = await ChangeAsync(fixture,
            "UPDATE item SET name = setval('item_ids', 5)::text || nextval('item_ids') || set_config('a.b', 'c', true) || " +
            "pg_notify('a', 'b') || pg_sleep(1) || pg_advisory_lock(1)");

        Assert.That(row.Output, Is.EqualTo($"{Refusal}nextval, pg_advisory_lock, pg_notify, pg_sleep, set_config\nNothing changed."));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RunAsync_RefusedFunctionWithAnUnusualName_IsNotNamed() {
        using QueryDatabase database = new(writes: true);
        database.Execute("CREATE FUNCTION \"odd name\"(int, int) RETURNS bool LANGUAGE sql VOLATILE AS 'SELECT true'; " +
                         "CREATE OPERATOR === (leftarg = int, rightarg = int, procedure = \"odd name\")");
        using ScriptRequestFixture fixture = await ChangingHostAsync(database);

        ScriptRequest row = await ChangeAsync(fixture, "UPDATE item SET name = 'x' WHERE id === 1");

        Assert.That(row.Output,
            Is.EqualTo("DiVoid did not run the statement: it calls a function which is not allowed\nNothing changed."));
        Assert.That(database.Items(), Is.EqualTo(Unchanged));
    }

    static void RewritesTheProbe(QueryDatabase database, string body) => database.Execute(
        "CREATE FUNCTION rewrite() RETURNS event_trigger LANGUAGE plpgsql AS $f$ BEGIN " +
        "IF current_setting('test.rewritten', true) IS DISTINCT FROM 'on' THEN " +
        "PERFORM set_config('test.rewritten', 'on', true); " +
        "EXECUTE format('CREATE OR REPLACE FUNCTION %s RETURNS void LANGUAGE sql BEGIN ATOMIC %s; END', " +
        $"(SELECT object_identity FROM pg_event_trigger_ddl_commands()), $b$ {body} $b$); END IF; END $f$; " +
        "CREATE EVENT TRIGGER rewrite ON ddl_command_end WHEN TAG IN ('CREATE FUNCTION') EXECUTE FUNCTION rewrite()");

    [TestCase($"SELECT {Plus}, {Count}, {Window}"), Parallelizable, Category("Unit")]
    [TestCase($"SELECT {Sleep}, {Count}, {Window}")]
    [TestCase($"SELECT {Sleep}, {Plus}, {Window}")]
    [TestCase($"SELECT {Sleep}, {Plus}, {Count}")]
    public async Task RunAsync_ProbeNotFoundWhole_RunsNothing(string seen) {
        using QueryDatabase database = new(writes: true);
        RewritesTheProbe(database, seen);
        using ScriptRequestFixture fixture = await ChangingHostAsync(database);

        ScriptRequest row = await ChangeAsync(fixture, "UPDATE item SET name = 'x' WHERE id = 1");

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Failed), row.Output);
        Assert.That(row.Output, Is.EqualTo($"{Unchecked}\nNothing changed."));
        Assert.That(UncheckedLog(fixture, row.Id).Level, Is.EqualTo(LogLevel.Error));
        Assert.That(database.Items(), Is.EqualTo(Unchanged));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RunAsync_ProbeFoundWholeAfterARewrite_Commits() {
        using QueryDatabase database = new(writes: true);
        RewritesTheProbe(database, $"SELECT {Sleep}, {Plus}, {Count}, {Window}");
        using ScriptRequestFixture fixture = await ChangingHostAsync(database);

        ScriptRequest row = await ChangeAsync(fixture, "UPDATE item SET name = 'x' WHERE id = 1");

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Succeeded), row.Output);
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RunAsync_ServerRefusingTheProbe_SaysItCannotCheck() {
        using QueryDatabase database = new(writes: true);
        database.Execute("CREATE FUNCTION closed() RETURNS event_trigger LANGUAGE plpgsql AS $f$ BEGIN RAISE 'closed'; END $f$; " +
                         "CREATE EVENT TRIGGER closed ON ddl_command_end WHEN TAG IN ('CREATE FUNCTION') EXECUTE FUNCTION closed()");
        using ScriptRequestFixture fixture = await ChangingHostAsync(database);

        ScriptRequest row = await ChangeAsync(fixture, "UPDATE item SET name = 'x' WHERE id = 1");

        Assert.That(row.Output, Is.EqualTo($"error P0001: {Unchecked}\nNothing changed."));
        (LogLevel level, Exception? exception, _) = UncheckedLog(fixture, row.Id);
        Assert.That(level, Is.EqualTo(LogLevel.Error));
        Assert.That((exception as PostgresException)?.MessageText, Is.EqualTo("closed"));
        Assert.That(database.Items(), Is.EqualTo(Unchanged));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RunAsync_LoginWhichMayNotReadTheCatalogue_IsNotToldItLacksTheTemporaryRight() {
        using QueryDatabase database = new(writes: true);
        database.Execute("REVOKE SELECT ON pg_catalog.pg_proc FROM PUBLIC");
        using ScriptRequestFixture fixture = await ChangingHostAsync(database);

        ScriptRequest row = await ChangeAsync(fixture, "UPDATE item SET name = 'x' WHERE id = 1");

        Assert.That(row.Output, Is.EqualTo($"error 42501: {Unchecked}\nNothing changed."));
        Assert.That(database.Items(), Is.EqualTo(Unchanged));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task RunAsync_LoginWithoutTemporaryRight_IsToldSo() {
        using QueryDatabase database = new(writes: true);
        database.Execute($"REVOKE TEMPORARY ON DATABASE {database.Login} FROM PUBLIC");
        using ScriptRequestFixture fixture = await ChangingHostAsync(database);

        ScriptRequest row = await ChangeAsync(fixture, "UPDATE item SET name = 'x' WHERE id = 1");

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Failed), row.Output);
        Assert.That(row.Output, Is.EqualTo(
            "error 42501: the login may not create temporary functions, which DiVoid needs to see what a statement calls. " +
            "It needs the TEMPORARY privilege on this database and USAGE on the language sql\nNothing changed."));
        Assert.That(database.Items(), Is.EqualTo(Unchanged));
    }

    [TestCase("SELECT bump()", "bump (not built in)"), Parallelizable, Category("Unit")]
    [TestCase("SELECT (1).shout", "shout (not built in)")]
    [TestCase("WITH a AS (SELECT digest('a', 'sha1') AS d) SELECT d FROM a", "digest (not built in)")]
    [TestCase("SELECT id FROM item WHERE id = own(1)", "own (not built in)")]
    [TestCase("SELECT setval('item_ids', 500)", "setval")]
    [TestCase("SELECT id FROM item; SELECT pg_notify('a', 'b')", "pg_notify")]
    [TestCase("SELECT pg_tablespace_size('pg_default')", "pg_tablespace_size")]
    public async Task ApproveAsync_ReadingQueryCallingARefusedFunction_NamesItAndRunsNothing(string query, string named) {
        using QueryDatabase database = new(writes: true);
        database.Execute("CREATE EXTENSION pgcrypto; " +
                         "CREATE FUNCTION own(int) RETURNS int LANGUAGE sql IMMUTABLE AS $$ SELECT setval('item_ids', 500)::int $$");
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(settings: database.Settings());

        ScriptRequest row = await ReadAsync(fixture, query);

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Failed), row.Output);
        Assert.That(row.Output, Is.EqualTo($"DiVoid did not run the query: it calls functions which are not allowed: {named}"));
        Assert.That(fixture.Logs.Messages.Where(message => message.Contains($"event=script-request.query.call-refused id={row.Id}")),
            Is.Not.Empty);
        Assert.That(database.Scalar<bool>("SELECT is_called FROM item_ids"), Is.False);
        Assert.That(database.Items(), Is.EqualTo(Unchanged));
    }

    [TestCase("pg_relation_size('item')"), Parallelizable, Category("Unit")]
    [TestCase("pg_total_relation_size('item')")]
    [TestCase("pg_table_size('item')")]
    [TestCase("pg_indexes_size('item')")]
    [TestCase("pg_database_size(current_database())")]
    public async Task ApproveAsync_ReadingQueryAskingForASize_ReadsIt(string size) {
        using QueryDatabase database = new();
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(settings: database.Settings());

        ScriptRequest row = await ReadAsync(fixture, $"SELECT {size} > 0 AS sized");

        Assert.That(row.Output, Is.EqualTo("[\"sized\"]\n[true]"));
        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Succeeded));
    }

    [TestCase("pg_relation_size", "'item'"), Parallelizable, Category("Unit")]
    [TestCase("pg_total_relation_size", "'item'")]
    [TestCase("pg_table_size", "'item'")]
    [TestCase("pg_indexes_size", "'item'")]
    [TestCase("pg_database_size", "current_database()")]
    public async Task RefuseAsync_SizeFunctionInAChangingStatement_IsNamed(string function, string argument) {
        using QueryDatabase database = new(writes: true);

        ScriptOutcome? outcome = await CheckAsync(database, $"UPDATE item SET name = {function}({argument})::text WHERE id = 1");

        Assert.That(outcome?.Output, Is.EqualTo($"{Refusal}{function}\nNothing changed."));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task ApproveAsync_ReadingQueryCallingAnOwnFunctionNamedLikeASizeFunction_NamesIt() {
        using QueryDatabase database = new();
        database.Execute("CREATE FUNCTION public.pg_table_size(int) RETURNS int LANGUAGE sql VOLATILE AS 'SELECT 1'");
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(settings: database.Settings());

        ScriptRequest row = await ReadAsync(fixture, "SELECT pg_table_size(1)");

        Assert.That(row.Output,
            Is.EqualTo("DiVoid did not run the query: it calls functions which are not allowed: pg_table_size (not built in)"));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task ApproveAsync_ReadingQueryCallingARefusedFunctionWithAnUnusualName_IsNotNamed() {
        using QueryDatabase database = new();
        database.Execute("CREATE FUNCTION \"odd name\"(int, int) RETURNS bool LANGUAGE sql VOLATILE AS 'SELECT true'; " +
                         "CREATE OPERATOR === (leftarg = int, rightarg = int, procedure = \"odd name\")");
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(settings: database.Settings());

        ScriptRequest row = await ReadAsync(fixture, "SELECT id FROM item WHERE id === 1");

        Assert.That(row.Output, Is.EqualTo("DiVoid did not run the query: it calls a function which is not allowed"));
    }

    [TestCase(false), Parallelizable, Category("Unit")]
    [TestCase(true)]
    public async Task ApproveAsync_ReadingLoginWhoseTransactionsAreReadOnlyByDefault_ReadsAsBefore(bool refused) {
        using QueryDatabase database = new();
        database.Execute($"ALTER ROLE {database.Login} SET default_transaction_read_only = on");
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(settings: database.Settings());

        ScriptRequest row = await ReadAsync(fixture,
            refused ? "SELECT pg_sleep(0)" : "SELECT current_setting('transaction_read_only') AS mode");

        Assert.That(row.Output, Is.EqualTo(refused
            ? "DiVoid did not run the query: it calls functions which are not allowed: pg_sleep"
            : "[\"mode\"]\n[\"on\"]"));
    }

    [TestCase("REVOKE TEMPORARY ON DATABASE {0} FROM PUBLIC"), Parallelizable, Category("Unit")]
    [TestCase("REVOKE USAGE ON LANGUAGE sql FROM PUBLIC")]
    public async Task ApproveAsync_ReadingLoginWithoutARightTheCheckNeeds_IsToldWhyInTheOutput(string revoke) {
        using QueryDatabase database = new();
        database.Execute(string.Format(revoke, database.Login));
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(settings: database.Settings());

        ScriptRequest row = await ReadAsync(fixture, "SELECT id FROM item");

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Failed), row.Output);
        Assert.That(row.Output, Is.EqualTo(
            "error 42501: the login may not create temporary functions, which DiVoid needs to see what a query calls. " +
            "It needs the TEMPORARY privilege on this database and USAGE on the language sql"));
        Assert.That(UncheckedLog(fixture, row.Id, "query").Level, Is.EqualTo(LogLevel.Error));
    }

    [Test, Parallelizable, Category("Unit")]
    public async Task ApproveAsync_ReadingQueryWithTheProbeNotFoundWhole_RunsNothing() {
        using QueryDatabase database = new();
        RewritesTheProbe(database, $"SELECT {Plus}, {Count}, {Window}");
        using ScriptRequestFixture fixture = await ScriptRequestFixture.CreateAsync(settings: database.Settings());

        ScriptRequest row = await ReadAsync(fixture, "SELECT id FROM item");

        Assert.That(row.State, Is.EqualTo(ScriptRequestState.Failed), row.Output);
        Assert.That(row.Output, Is.EqualTo("DiVoid cannot check queries on this database"));
        Assert.That(UncheckedLog(fixture, row.Id, "query").Level, Is.EqualTo(LogLevel.Error));
    }
}
