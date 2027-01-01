using System.Text.RegularExpressions;
using Backend.Models.ScriptRequests;

namespace Backend.Services.ScriptRequests;

/// <summary>Refuses a changing statement which a person can not read whole or which takes values from elsewhere.</summary>
public static class ScriptChangeCheck {
    static readonly Regex Token = new(
        """\G(?:(?<space>\s+)|(?<text>'(?:[^'\n]|'')*')|(?<name>"[\p{L}0-9_]+")|(?<word>[\p{L}_][\p{L}0-9_]*)|(?<number>[0-9]+(?:\.[0-9]*)?|\.[0-9]+)|(?<sign>::|[^'"$]))""",
        RegexOptions.CultureInvariant);

    static readonly Regex TableName = new(@"^[A-Za-z0-9_]{1,63}\.[A-Za-z0-9_]{1,63}\z", RegexOptions.CultureInvariant);
    static readonly string[] Kinds = ["INSERT", "UPDATE", "DELETE"];
    static readonly string[] FromElsewhere = ["SELECT", "TABLE", "WITH", "USING", "RETURNING", "CAST"];
    static readonly string[] BeforeABracket = ["IN", "VALUES", "AND", "OR", "NOT", "WHERE"];
    static readonly string[] BeforeTheTable = ["INTO", "FROM", "ONLY"];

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
        List<Match> tokens = Read(statement);
        string kind = tokens.Count > 0 ? tokens[0].Value.ToUpperInvariant() : null;
        if (!Kinds.Contains(kind))
            throw new ArgumentException("A changing statement begins with INSERT, UPDATE or DELETE");

        Require(tokens, kind);
        return new() { Kind = kind.ToLowerInvariant(), Table = table, Rows = rows.Value };
    }

    static List<Match> Read(string statement) {
        List<Match> tokens = [];
        for (int position = 0; position < statement.Length;) {
            Match token = Token.Match(statement, position);
            if (!token.Success)
                throw new ArgumentException("A text value is written '...' without a line break, a quoted name holds letters, digits and " +
                                            "underscore only, and $ is not allowed outside a text value");

            bool quoted = token.Groups["text"].Success || token.Groups["name"].Success;
            if (quoted && position > 0 && (char.IsLetterOrDigit(statement[position - 1]) || statement[position - 1] is '_' or '&'))
                throw new ArgumentException("A text value or a quoted name is written without a letter or sign in front of it");

            if (!token.Groups["space"].Success)
                tokens.Add(token);
            position += token.Length;
        }

        return tokens;
    }

    static string Word(List<Match> tokens, int position) =>
        position >= 0 && position < tokens.Count ? tokens[position].Value.ToUpperInvariant() : null;

    static void Require(List<Match> tokens, string kind) {
        int table = 1;
        while (BeforeTheTable.Contains(Word(tokens, table)))
            table++;

        int qualifier = Word(tokens, table + 1) == "." ? table + 1 : -1;
        int afterTable = qualifier < 0 ? table + 1 : table + 3;
        int columnList = kind != "INSERT" ? -1 : Word(tokens, afterTable) == "AS" ? afterTable + 2 : afterTable;
        int set = tokens.FindIndex(token => token.Value.Equals("SET", StringComparison.OrdinalIgnoreCase));

        for (int i = 0; i < tokens.Count; i++) {
            string value = Word(tokens, i);
            string before = Word(tokens, i - 1);
            if (value == "::" || FromElsewhere.Contains(value) || value == "FROM" && before != "DELETE")
                throw new ArgumentException($"A changing statement takes nothing from elsewhere: '{value}' is not allowed");

            bool clause = before == "SET" && i - 1 == set && (kind == "UPDATE" || Word(tokens, i - 2) == "UPDATE");
            bool call = value == "(" && i != columnList && i > 0 &&
                        (tokens[i - 1].Groups["name"].Success ||
                         tokens[i - 1].Groups["word"].Success && !clause && !BeforeABracket.Contains(before));
            if (call)
                throw new ArgumentException($"A changing statement calls no function: '{tokens[i - 1].Value}(' is not allowed");
        }

        if (tokens.Where((token, position) => token.Value == "." && position != qualifier).Any())
            throw new ArgumentException("A changing statement names a column without anything in front: '.' stands between schema " +
                                        "and table only");
    }
}
