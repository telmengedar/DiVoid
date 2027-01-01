using System.Text.RegularExpressions;
using Backend.Models.ScriptRequests;
using Npgsql;

namespace Backend.Services.ScriptRequests;

/// <summary>Asks the server which functions a query or changing statement calls and refuses those which can act outside its transaction or copy unnamed tables.</summary>
public static class ScriptCallCheck {
    const string Savepoint = "divoid_call_check";
    const string Probe = "pg_temp.divoid_probe";
    const string Checked = "pg_temp.divoid_statement";
    const string NotPermitted = "42501";
    const string ProbeBody = "SELECT pg_catalog.pg_sleep(0), 1 OPERATOR(pg_catalog.+) 1, pg_catalog.count(*), " +
                             "pg_catalog.row_number() OVER ()";

    const string Calls = """
        SELECT DISTINCT found.call[1], p.proname::text, p.oid < 16384, p.provolatile = 'v'
        FROM pg_catalog.pg_proc f
        CROSS JOIN LATERAL pg_catalog.regexp_matches(f.prosqlbody::text, ':(funcid|opfuncid|aggfnoid|winfnoid) ([0-9]+)', 'g') AS found(call)
        JOIN pg_catalog.pg_proc p ON p.oid = found.call[2]::pg_catalog.oid
        WHERE f.oid = $1::pg_catalog.regprocedure
        """;

    static readonly (string Field, string Name)[] Probed =
        [("funcid", "pg_sleep"), ("opfuncid", "int4pl"), ("aggfnoid", "count"), ("winfnoid", "row_number")];

    static readonly string[] Harmless = ["random", "gen_random_uuid", "clock_timestamp"];
    static readonly string[] HarmlessWhenReading = [
        "pg_relation_size", "pg_total_relation_size", "pg_table_size", "pg_indexes_size", "pg_database_size"
    ];
    static readonly string[] CopiesUnnamedTables = [
        "table_to_xml", "table_to_xml_and_xmlschema", "schema_to_xml", "schema_to_xml_and_xmlschema", "database_to_xml",
        "database_to_xml_and_xmlschema"
    ];

    static readonly Regex Name = new(@"^[A-Za-z0-9_]{1,63}\z", RegexOptions.CultureInvariant);

    /// <summary>Analyses the statement on the server without running it and leaves the transaction as it was.</summary>
    /// <param name="id">The request.</param>
    /// <param name="transaction">The open transaction.</param>
    /// <param name="statement">The statement.</param>
    /// <param name="reading">Whether it is a reading query, which may also ask for sizes and decides the words of a refusal.</param>
    /// <param name="logger">The log.</param>
    /// <param name="ct">Cancelled when the run has to stop now.</param>
    /// <returns>Why it must not run, null when it may.</returns>
    public static async Task<ScriptOutcome> RefuseAsync(long id, NpgsqlTransaction transaction, string statement, bool reading,
        ILogger logger, CancellationToken ct) {
        string kind = reading ? "query" : "statement";
        string uncheckable = $"DiVoid cannot check {(reading ? "queries" : "statements")} on this database";
        ScriptOutcome NotRun(string reason) => reading ? new(null, reason) : ScriptStatement.NotRun(reason);

        await transaction.SaveAsync(Savepoint, ct);

        List<(string Field, string Name, bool BuiltIn, bool Volatile)> probed;
        bool created = false;
        try {
            await CreateAsync(transaction, Probe, ProbeBody, ct);
            created = true;
            probed = await CallsAsync(transaction, Probe, ct);
        } catch (PostgresException refusal) {
            logger.LogError(refusal, reading
                ? "event=script-request.query.unchecked id={Id} code={Code}"
                : "event=script-request.change.unchecked id={Id} code={Code}", id, refusal.SqlState);
            string reason = !created && refusal.SqlState == NotPermitted
                ? $"the login may not create temporary functions, which DiVoid needs to see what a {kind} calls. " +
                  "It needs the TEMPORARY privilege on this database and USAGE on the language sql"
                : uncheckable;
            return NotRun($"error {refusal.SqlState}: {reason}");
        }

        if (Probed.Any(expected => !probed.Any(call => (call.Field, call.Name) == expected))) {
            logger.LogError(reading
                ? "event=script-request.query.unchecked id={Id}"
                : "event=script-request.change.unchecked id={Id}", id);
            return NotRun(uncheckable);
        }

        await CreateAsync(transaction, Checked, statement, ct);
        List<(string Field, string Name, bool BuiltIn, bool Volatile)> calls = await CallsAsync(transaction, Checked, ct);
        await transaction.RollbackAsync(Savepoint, ct);
        await transaction.ReleaseAsync(Savepoint, ct);

        (string Name, bool BuiltIn)[] refused = calls.Where(call => !Allowed(call.Field, call.Name, call.BuiltIn, call.Volatile, reading))
            .Select(call => (call.Name, call.BuiltIn)).Distinct().ToArray();
        if (refused.Length == 0)
            return null;

        logger.LogInformation(reading
            ? "event=script-request.query.call-refused id={Id}"
            : "event=script-request.change.call-refused id={Id}", id);
        string names = string.Join(", ", refused.Where(function => Name.IsMatch(function.Name))
            .Select(function => function.BuiltIn ? function.Name : $"{function.Name} (not built in)")
            .Order(StringComparer.Ordinal).Take(5));
        return NotRun(names.Length == 0
            ? $"DiVoid did not run the {kind}: it calls a function which is not allowed"
            : $"DiVoid did not run the {kind}: it calls functions which are not allowed: {names}");
    }

    static bool Allowed(string field, string name, bool builtIn, bool isVolatile, bool reading) =>
        builtIn
            ? isVolatile ? Harmless.Contains(name) || reading && HarmlessWhenReading.Contains(name) : !CopiesUnnamedTables.Contains(name)
            : field == "opfuncid" && !isVolatile;

    static async Task CreateAsync(NpgsqlTransaction transaction, string function, string body, CancellationToken ct) {
        await using NpgsqlBatch create = new(transaction.Connection, transaction);
        create.BatchCommands.Add(new NpgsqlBatchCommand(
            $"CREATE FUNCTION {function}() RETURNS pg_catalog.void LANGUAGE sql BEGIN ATOMIC {body}\n; END"));
        await create.ExecuteNonQueryAsync(ct);
    }

    static async Task<List<(string Field, string Name, bool BuiltIn, bool Volatile)>> CallsAsync(NpgsqlTransaction transaction,
        string function, CancellationToken ct) {
        List<(string Field, string Name, bool BuiltIn, bool Volatile)> calls = [];
        await using NpgsqlCommand read = new(Calls, transaction.Connection, transaction) { Parameters = { new() { Value = $"{function}()" } } };
        await using NpgsqlDataReader reader = await read.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            calls.Add((reader.GetString(0), reader.GetString(1), reader.GetBoolean(2), reader.GetBoolean(3)));

        return calls;
    }
}
