using System.Data;
using System.Net;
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
    static readonly Regex Relation = new("^permission denied for (table|view|materialized view) ");
    const string ColumnHint = "Rights to read are given per column: name only columns the login may read. " +
                              "SELECT * and a whole row fail when one column is not granted.";
    static readonly uint[] Numbers = [20, 21, 23, 26, 700, 701, 1700];
    static readonly Regex Number = new(@"^-?[0-9]+(\.[0-9]+)?([eE][+-]?[0-9]+)?\z");

    /// <inheritdoc />
    public async Task<ScriptOutcome> RunAsync(long id, ScriptQueryRun run, CancellationToken ct) {
        using CancellationTokenSource budget = new(limits.Run);
        await using QueryRelay relay = new(id, run.Access.Host, run.Access.Port, limits.Run + limits.Close, logger);
        using CancellationTokenRegistration stop = ct.Register(() => {
            relay.CutAfter(limits.Close);
            budget.CancelAfter(TimeSpan.Zero);
        });
        await using NpgsqlDataSource source = Source(run.Access, relay.Port);
        NpgsqlConnection connection = source.CreateConnection();
        ScriptOutcome outcome;
        try {
            outcome = await ExchangeAsync(id, connection, run, budget.Token);
        } catch (Exception) when (budget.IsCancellationRequested) {
            string ended = ct.IsCancellationRequested ? "DiVoid stopped and ended the" : "the time limit ended the";
            outcome = run.Change == null ? Failed("57014", $"{ended} query") : ScriptStatement.Failed("57014", $"{ended} statement");
        } catch (PostgresException exception) {
            logger.LogInformation("event=script-request.query.refused id={Id} code={Code}", id, exception.SqlState);
            outcome = run.Change == null ? Failed(exception.SqlState, exception.MessageText) : ScriptStatement.Refused(exception);
        } catch (Exception exception) {
            logger.LogError("event=script-request.query.failed id={Id} error={Error} trace={Trace}", id, exception.GetType().Name,
                exception.StackTrace);
            outcome = run.Change == null ? new(null, "DiVoid got no result from the database") : ScriptStatement.Unreached();
        }

        relay.CutAfter(limits.Close);
        await CloseAsync(id, connection);
        return outcome;
    }

    static string ConnectionString(ScriptAccess access, int relay) => new NpgsqlConnectionStringBuilder {
        Host = IPAddress.Loopback.ToString(),
        Port = relay,
        Database = access.Database,
        Username = access.User,
        Password = access.Password,
        SslMode = SslMode.Disable,
        GssEncryptionMode = GssEncryptionMode.Disable,
        ChannelBinding = ChannelBinding.Disable,
        RequireAuth = "ScramSHA256",
        Pooling = false,
        CommandTimeout = 0,
        Timezone = "UTC"
    }.ConnectionString;

    static NpgsqlDataSource Source(ScriptAccess access, int relay) {
        NpgsqlDataSourceBuilder builder = new(ConnectionString(access, relay));
        builder.ConfigureTypeLoading(loading => loading.EnableTypeLoading(false));
        return builder.Build();
    }

    async Task<ScriptOutcome> ExchangeAsync(long id, NpgsqlConnection connection, ScriptQueryRun run, CancellationToken ct) {
        await connection.OpenAsync(ct);
        NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct);
        long longest = (long)limits.Run.TotalMilliseconds;
        long open = run.Change == null ? longest : longest + (long)limits.Close.TotalMilliseconds;
        string access = run.Change == null ? "SET TRANSACTION READ WRITE; " : "";
        await using (NpgsqlCommand setup = new(
                         $"{access}SET LOCAL statement_timeout = {longest}; " +
                         "SET LOCAL standard_conforming_strings = on; SET LOCAL backslash_quote = safe_encoding; " +
                         $"SET LOCAL lock_timeout = {(long)limits.LockWait.TotalMilliseconds}; " +
                         $"SELECT set_config(name, '{open}', true) FROM pg_settings WHERE name = 'transaction_timeout'",
                         connection, transaction))
            await setup.ExecuteNonQueryAsync(ct);

        return run.Change == null
            ? await ReadAsync(id, connection, transaction, run.Query, ct)
            : await ScriptStatement.CommitAsync(id, transaction, run.Query, run.Change, logger, ct);
    }

    async Task CloseAsync(long id, NpgsqlConnection connection) {
        try {
            await connection.DisposeAsync();
        } catch (Exception exception) {
            logger.LogWarning(exception, "event=script-request.query.close.failed id={Id}", id);
        }
    }

    static ScriptOutcome Failed(string code, string message) {
        string error = $"error {code}: {message}";
        if (error.Length > MaximumErrorLength)
            error = error[..(error.SplitsSurrogatePair(MaximumErrorLength) ? MaximumErrorLength - 1 : MaximumErrorLength)];
        if (code == NotPermitted && Relation.IsMatch(message))
            error += $"\n{ColumnHint}";
        return new(null, error);
    }

    async Task<ScriptOutcome> ReadAsync(long id, NpgsqlConnection connection, NpgsqlTransaction transaction, string query,
        CancellationToken ct) {
        ScriptOutcome refused = await ScriptCallCheck.RefuseAsync(id, transaction, query, true, logger, ct);
        if (refused != null)
            return refused;

        await using (NpgsqlBatch declare = new(connection, transaction)) {
            declare.BatchCommands.Add(new NpgsqlBatchCommand("SET TRANSACTION READ ONLY"));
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
            NpgsqlDataReader reader = await fetch.ExecuteReaderAsync(CommandBehavior.SequentialAccess, ct);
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
                await reader.DisposeAsync();
            }
        }

        if (cut)
            result.Append($"\ncut after {rows} rows");

        return new(null, result.ToString().TrimStart('\n'), Accepted: true);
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
