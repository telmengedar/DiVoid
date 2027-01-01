using System.Text.RegularExpressions;
using Backend.Models.ScriptRequests;

namespace Backend.Services.ScriptRequests;

/// <summary>Refuses a changing statement which a person can not read whole or which returns rows.</summary>
public static class ScriptChangeCheck {
    static readonly Regex Token = new(
        """\G(?:(?<space>\s+)|(?<text>'(?:[^'\n]|'')*')|(?<name>"[\p{L}0-9_]+")|[\p{L}_][\p{L}0-9_]*|[^'"$])""",
        RegexOptions.CultureInvariant);

    static readonly Regex TableName = new(@"^[A-Za-z0-9_]{1,63}\.[A-Za-z0-9_]{1,63}\z", RegexOptions.CultureInvariant);
    static readonly string[] Kinds = ["INSERT", "UPDATE", "DELETE"];

    /// <summary>Checks a changing statement with what it states to change.</summary>
    /// <param name="statement">The statement as asked for.</param>
    /// <param name="table">The table as <c>schema.name</c>.</param>
    /// <param name="rows">The number of rows.</param>
    /// <returns>What to freeze beside the statement.</returns>
    public static ScriptChange Freeze(string statement, string table, long? rows) {
        if (table == null || !TableName.IsMatch(table))
            throw new ArgumentException("A change names its table as schema.name, of letters, digits and underscore");
        if (rows is not > 0)
            throw new ArgumentException("A change states how many rows change, 1 or more");

        statement ??= "";
        ScriptQueryCheck.RequireReadable(statement);
        List<string> tokens = Read(statement);
        string kind = tokens.FirstOrDefault()?.ToUpperInvariant();
        if (!Kinds.Contains(kind))
            throw new ArgumentException("A changing statement begins with INSERT, UPDATE or DELETE");
        if (tokens.Contains("RETURNING", StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException("A changing statement returns no rows: 'RETURNING' is not allowed");

        return new() { Kind = kind.ToLowerInvariant(), Table = table, Rows = rows.Value };
    }

    static List<string> Read(string statement) {
        List<string> tokens = [];
        for (int position = 0; position < statement.Length;) {
            Match token = Token.Match(statement, position);
            if (!token.Success)
                throw new ArgumentException("A text value is written '...' without a line break, a quoted name holds letters, digits and " +
                                            "underscore only, and $ is not allowed outside a text value");

            bool quoted = token.Groups["text"].Success || token.Groups["name"].Success;
            if (quoted && position > 0 && (char.IsLetterOrDigit(statement[position - 1]) || statement[position - 1] is '_' or '&'))
                throw new ArgumentException("A text value or a quoted name is written without a letter or sign in front of it");

            if (!token.Groups["space"].Success)
                tokens.Add(token.Value);
            position += token.Length;
        }

        return tokens;
    }
}
