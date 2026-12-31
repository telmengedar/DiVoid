using System.Data;
using System.Text;
using System.Text.RegularExpressions;
using Backend.Extensions;
using Backend.Models.ScriptRequests;
using Npgsql;
using Pooshit.Json;

namespace Backend.Services.ScriptRequests;

/// <inheritdoc />
public sealed class ScriptQueryRunner(QueryLimits limits, ILogger<ScriptQueryRunner> logger) : IScriptQueryRunner {
    const int MaximumErrorLength = 500;
    const uint Boolean = 16;
    const string Cursor = "divoid_query";
    const string NotPermitted = "42501";
    const string ColumnHint = "Rights to read are given per column: name only columns the login may read. " +
                              "SELECT * and a whole row fail when one column is not granted.";
    static readonly uint[] Numbers = [20, 21, 23, 26, 700, 701, 1700];
    static readonly Regex Number = new(@"^-?[0-9]+(\.[0-9]+)?([eE][+-]?[0-9]+)?\z");

    /// <inheritdoc />
    public async Task<ScriptOutcome> RunAsync(long id, ScriptQueryRun run, CancellationToken ct) {
        using CancellationTokenSource budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(limits.Run);
        try {
            await using NpgsqlConnection connection = new(ConnectionString(run.Access));
            await connection.OpenAsync(budget.Token);
            await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(budget.Token);
            await using (NpgsqlCommand setup = new(
                             $"SET TRANSACTION READ ONLY; SET LOCAL statement_timeout = {(long)limits.Run.TotalMilliseconds}; " +
                             $"SET LOCAL lock_timeout = {(long)limits.LockWait.TotalMilliseconds}", connection, transaction))
                await setup.ExecuteNonQueryAsync(budget.Token);

            return await ReadAsync(connection, transaction, run.Query, budget.Token);
        } catch (Exception) when (budget.IsCancellationRequested) {
            return Failed("57014", ct.IsCancellationRequested ? "DiVoid stopped and ended the query" : "the time limit ended the query");
        } catch (PostgresException exception) {
            logger.LogInformation("event=script-request.query.refused id={Id} code={Code}", id, exception.SqlState);
            return Failed(exception.SqlState, exception.MessageText);
        } catch (Exception exception) {
            logger.LogError(exception, "event=script-request.query.failed id={Id}", id);
            return new(null, "DiVoid got no result from the database", Told: "Error: no result from the database");
        }
    }

    static string ConnectionString(ScriptAccess access) => new NpgsqlConnectionStringBuilder {
        Host = access.Host,
        Port = access.Port,
        Database = access.Database,
        Username = access.User,
        Password = access.Password,
        SslMode = SslMode.Require,
        Pooling = false,
        CommandTimeout = 0,
        Timezone = "UTC"
    }.ConnectionString;

    static ScriptOutcome Failed(string code, string message) {
        string error = $"error {code}: {message}";
        if (error.Length > MaximumErrorLength)
            error = error[..(error.SplitsSurrogatePair(MaximumErrorLength) ? MaximumErrorLength - 1 : MaximumErrorLength)];
        if (code == NotPermitted)
            error += $"\n{ColumnHint}";
        return new(null, error, Told: $"Error: {code}");
    }

    async Task<ScriptOutcome> ReadAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string query, CancellationToken ct) {
        await using (NpgsqlBatch declare = new(connection, transaction)) {
            declare.BatchCommands.Add(new NpgsqlBatchCommand($"DECLARE {Cursor} NO SCROLL CURSOR FOR {query}"));
            await declare.ExecuteNonQueryAsync(ct);
        }

        await using NpgsqlCommand fetch = new($"FETCH NEXT FROM {Cursor}", connection, transaction) { AllResultTypesAreUnknown = true };
        StringBuilder result = new();
        char[] buffer = new char[limits.Bytes];
        int left = limits.Bytes;
        int rows = 0;
        bool cut = false;
        for (bool first = true; !cut; first = false) {
            await using NpgsqlDataReader reader = await fetch.ExecuteReaderAsync(CommandBehavior.SequentialAccess, ct);
            if (first) {
                string header = Json.WriteString(Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToArray());
                left -= Encoding.UTF8.GetByteCount(header);
                cut = left < 0;
                result.Append(cut ? "" : header);
            }

            if (cut || !await reader.ReadAsync(ct))
                break;

            string line = rows < limits.Rows ? await LineAsync(reader, buffer, left - 1, ct) : null;
            if (line == null)
                cut = true;
            else {
                result.Append('\n').Append(line);
                left -= Encoding.UTF8.GetByteCount(line) + 1;
                rows++;
            }
        }

        if (cut)
            result.Append($"\ncut after {rows} rows");

        return new(null, result.ToString().TrimStart('\n'), Accepted: true, Told: cut ? $"Rows: {rows}\nCut: yes" : $"Rows: {rows}");
    }

    static async Task<string> LineAsync(NpgsqlDataReader reader, char[] buffer, int capacity, CancellationToken ct) {
        StringBuilder line = new("[");
        for (int i = 0; i < reader.FieldCount; i++) {
            string value = await ValueAsync(reader, i, buffer, capacity - line.Length, ct);
            if (value == null)
                return null;
            line.Append(i == 0 ? "" : ",").Append(value);
        }

        string written = line.Append(']').ToString();
        return Encoding.UTF8.GetByteCount(written) <= capacity ? written : null;
    }

    static async Task<string> ValueAsync(NpgsqlDataReader reader, int column, char[] buffer, int capacity, CancellationToken ct) {
        if (capacity <= 0)
            return null;
        if (await reader.IsDBNullAsync(column, ct))
            return "null";

        uint type = reader.GetDataTypeOID(column);
        using TextReader source = await reader.GetTextReaderAsync(column, ct);
        int read = await source.ReadBlockAsync(buffer.AsMemory(0, capacity), ct);
        if (read == capacity)
            return null;

        string text = new(buffer, 0, read);
        if (type == Boolean)
            return text == "t" ? "true" : "false";

        return Numbers.Contains(type) && Number.IsMatch(text) ? text : Json.WriteString(text);
    }
}
