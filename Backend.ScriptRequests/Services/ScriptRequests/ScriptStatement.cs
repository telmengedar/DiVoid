using System.Text.RegularExpressions;
using Backend.Models.ScriptRequests;
using Npgsql;

namespace Backend.Services.ScriptRequests;

/// <summary>Runs one changing statement and commits it only when it changed what was stated and nothing else.</summary>
public static class ScriptStatement {
    const string NothingChanged = "Nothing changed.";
    const string NoAnswer = "The commit was sent and no answer came. The change may or may not have happened.";

    const string Counts = """
        SELECT s.schemaname || '.' || s.relname, s.n_tup_ins, s.n_tup_upd, s.n_tup_del
        FROM pg_catalog.pg_stat_xact_all_tables s
        WHERE s.n_tup_ins + s.n_tup_upd + s.n_tup_del > 0
          AND s.relid NOT IN (SELECT c.reltoastrelid FROM pg_catalog.pg_class c
                              JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
                              WHERE n.nspname || '.' || c.relname = $1)
        ORDER BY 1
        """;

    static readonly Regex Name = new(@"^[A-Za-z0-9_]{1,63}\z", RegexOptions.CultureInvariant);

    /// <summary>Executes the statement in the transaction and commits it, or leaves it uncommitted.</summary>
    /// <param name="id">The request.</param>
    /// <param name="transaction">The open transaction.</param>
    /// <param name="statement">The statement.</param>
    /// <param name="change">What it has to do.</param>
    /// <param name="logger">The log.</param>
    /// <param name="ct">Cancelled when the run has to stop now.</param>
    /// <returns>How it ended.</returns>
    public static async Task<ScriptOutcome> CommitAsync(long id, NpgsqlTransaction transaction, string statement, ScriptChange change,
        ILogger logger, CancellationToken ct) {
        ScriptOutcome refused = await ScriptCallCheck.RefuseAsync(id, transaction, statement, false, logger, ct);
        if (refused != null)
            return refused;

        Dictionary<string, (long Inserted, long Updated, long Deleted)> before = await CountAsync(transaction, change.Table, ct);
        NpgsqlConnection connection = transaction.Connection;
        long reported;
        await using (NpgsqlBatch batch = new(connection, transaction)) {
            batch.BatchCommands.Add(new NpgsqlBatchCommand(statement));
            reported = await batch.ExecuteNonQueryAsync(ct);
        }

        await using (NpgsqlCommand deferred = new("SET CONSTRAINTS ALL IMMEDIATE", connection, transaction))
            await deferred.ExecuteNonQueryAsync(ct);

        Dictionary<string, (long Inserted, long Updated, long Deleted)> after = await CountAsync(transaction, change.Table, ct);
        List<(string Table, long Inserted, long Updated, long Deleted)> counted = before.Keys.Union(after.Keys)
            .Order(StringComparer.Ordinal)
            .Select(table => (Table: table, Before: before.GetValueOrDefault(table), After: after.GetValueOrDefault(table)))
            .Where(read => read.Before != read.After)
            .Select(read => (read.Table, read.After.Inserted - read.Before.Inserted, read.After.Updated - read.Before.Updated,
                read.After.Deleted - read.Before.Deleted))
            .ToList();

        (string Table, long Inserted, long Updated, long Deleted) stated = (change.Table, change.Kind == "insert" ? change.Rows : 0,
            change.Kind == "update" ? change.Rows : 0, change.Kind == "delete" ? change.Rows : 0);
        if (reported != change.Rows || counted.Count != 1 || counted[0] != stated) {
            logger.LogInformation("event=script-request.change.mismatch id={Id}", id);
            string found = counted.Count == 0 ? "nothing" : string.Join("; ", counted.Select(Described));
            return new(null, $"{NothingChanged} Stated: {Described(stated)} and nothing else.\n" +
                             $"The statement reported {reported} and would have changed: {found}");
        }

        ct.ThrowIfCancellationRequested();
        try {
            await transaction.CommitAsync(ct);
        } catch (Exception exception) when (!IsRefusal(exception)) {
            logger.LogError("event=script-request.change.unanswered id={Id} error={Error}", id, exception.GetType().Name);
            return new(null, NoAnswer, true);
        }

        return new(null, Described(stated), Accepted: true);
    }

    /// <summary>What is said of a statement the database refused: the code and plain names, never its message.</summary>
    /// <param name="refusal">The error of the server.</param>
    /// <returns>The failed outcome.</returns>
    public static ScriptOutcome Refused(PostgresException refusal) {
        string names = string.Join(", ", new[] { (Part: "table", Value: refusal.TableName), (Part: "constraint", Value: refusal.ConstraintName) }
            .Where(named => named.Value != null && Name.IsMatch(named.Value))
            .Select(named => $"{named.Part} {named.Value}"));
        return Failed(refusal.SqlState, $"the database refused the statement{(names.Length == 0 ? "" : $" ({names})")}");
    }

    /// <summary>What is said of a statement which was not committed, with the reason.</summary>
    /// <param name="reason">A text which holds nothing of the server.</param>
    /// <returns>The failed outcome.</returns>
    public static ScriptOutcome NotRun(string reason) => new(null, $"{reason}\n{NothingChanged}");

    /// <summary>What is said of a statement which ended before its commit.</summary>
    /// <param name="code">The error code.</param>
    /// <param name="reason">A fixed text.</param>
    /// <returns>The failed outcome.</returns>
    public static ScriptOutcome Failed(string code, string reason) => NotRun($"error {code}: {reason}");

    /// <summary>What is said when the database gave nothing to go by before the commit.</summary>
    /// <returns>The failed outcome.</returns>
    public static ScriptOutcome Unreached() => NotRun("DiVoid got no result from the database");

    static bool IsRefusal(Exception exception) =>
        (exception as PostgresException ?? exception.InnerException as PostgresException)?.InvariantSeverity == "ERROR";

    static async Task<Dictionary<string, (long Inserted, long Updated, long Deleted)>> CountAsync(NpgsqlTransaction transaction,
        string table, CancellationToken ct) {
        Dictionary<string, (long Inserted, long Updated, long Deleted)> counted = [];
        await using NpgsqlCommand count = new(Counts, transaction.Connection, transaction) { Parameters = { new() { Value = table } } };
        await using NpgsqlDataReader reader = await count.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            counted.Add(reader.GetString(0), (reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3)));

        return counted;
    }

    static string Described((string Table, long Inserted, long Updated, long Deleted) counted) {
        (long Count, string Done)[] parts = [(counted.Inserted, "added"), (counted.Updated, "changed"), (counted.Deleted, "deleted")];
        string rows = string.Join(", ", parts.Where(part => part.Count != 0)
            .Select(part => $"{part.Count} {(part.Count == 1 ? "row" : "rows")} {part.Done}"));
        return $"{rows} in {counted.Table}";
    }
}
