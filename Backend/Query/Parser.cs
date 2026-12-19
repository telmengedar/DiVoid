namespace Backend.Query;

internal sealed class Parser(string input) {
    static readonly HashSet<string> AllowedKeys = ["id", "type", "name", "status", "severity", "refinement"];

    int pos = 0;

    int Column => pos + 1;

    char Peek() => pos < input.Length ? input[pos] : '\0';

    char Consume() {
        if (pos >= input.Length)
            throw new PathQueryParseException(Column, "unexpected end of input");
        return input[pos++];
    }

    void Expect(char ch) {
        char got = Consume();
        if (got != ch)
            throw new PathQueryParseException(Column, $"expected '{ch}', got '{got}'");
    }

    public PathQuery ParsePath() {
        List<HopSegment> hops = new List<HopSegment>();
        hops.Add(ParseSegment());
        while (Peek() == '/') {
            pos++;
            hops.Add(ParseSegment());
        }
        if (pos < input.Length)
            throw new PathQueryParseException(Column, $"unexpected character '{Peek()}' — expected '/' or end of input");

        if (hops[0].Predicates.Length == 0)
            throw new PathQueryParseException(1,
                "first hop must specify at least one predicate; an unconstrained [] first segment makes the path query equivalent to the bare /api/nodes endpoint");

        return new PathQuery { Hops = hops.ToArray() };
    }

    HopSegment ParseSegment() {
        if (Peek() == '!')
            throw new PathQueryParseException(Column, "operator '!' is reserved and not yet supported");

        if (Peek() == '(')
            throw new PathQueryParseException(Column, "parenthesised boolean expressions are reserved and not yet supported");

        Expect('[');

        if (Peek() == ']') {
            pos++;
            return new HopSegment { Predicates = [], Negated = false };
        }

        List<HopPredicate> predicates = new List<HopPredicate>();
        predicates.Add(ParsePredicate());
        while (Peek() == ',') {
            pos++;
            predicates.Add(ParsePredicate());
        }

        Expect(']');
        return new HopSegment { Predicates = predicates.ToArray(), Negated = false };
    }

    HopPredicate ParsePredicate() {
        int keyStart = Column;
        string key = ParseBareToken(stopAt: ":]|,/[\"");
        if (key.Length == 0)
            throw new PathQueryParseException(keyStart, "expected a key name");

        if (!AllowedKeys.Contains(key))
            throw new PathQueryParseException(keyStart,
                $"unsupported key '{key}' (allowed: id, type, name, status, severity, refinement)");

        Expect(':');

        List<string> values = new List<string>();
        values.Add(ParseValue());
        while (Peek() == '|') {
            pos++;
            values.Add(ParseValue());
        }

        return new HopPredicate { Key = key, Values = values.ToArray(), Negated = false };
    }

    string ParseValue() {
        if (Peek() == '!')
            throw new PathQueryParseException(Column, "operator '!' is reserved and not yet supported");

        if (Peek() == '"')
            return ParseQuotedString();

        int start = Column;
        string tok = ParseBareToken(stopAt: ",]|/[\"");
        if (tok.Length == 0)
            throw new PathQueryParseException(start, "expected a value");
        return tok;
    }

    string ParseBareToken(string stopAt) {
        int start = pos;
        while (pos < input.Length && !stopAt.Contains(input[pos]) && !char.IsWhiteSpace(input[pos]))
            pos++;
        return input.Substring(start, pos - start);
    }

    string ParseQuotedString() {
        int openCol = Column;
        Expect('"');
        System.Text.StringBuilder sb = new System.Text.StringBuilder();
        while (true) {
            if (pos >= input.Length)
                throw new PathQueryParseException(openCol, "unterminated quoted string");
            char ch = input[pos++];
            if (ch == '"') break;
            if (ch == '\\') {
                if (pos >= input.Length)
                    throw new PathQueryParseException(Column, "unexpected end after backslash in quoted string");
                char esc = input[pos++];
                switch (esc) {
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    default:
                        throw new PathQueryParseException(Column, $"unrecognised escape '\\{esc}'");
                }
            } else {
                sb.Append(ch);
            }
        }
        return sb.ToString();
    }
}
