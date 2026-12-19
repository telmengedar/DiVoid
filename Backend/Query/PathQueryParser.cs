namespace Backend.Query;

/// <summary>
/// hand-written recursive-descent parser for the DiVoid path-query grammar.
///
/// Grammar (informal EBNF):
/// <code>
///   path        = segment ( "/" segment )*
///   segment     = "[" predicate ( "," predicate )* "]"
///               | "[" "]"
///   predicate   = key ":" valueList
///   key         = "id" | "type" | "name" | "status" | "severity" | "refinement"
///   valueList   = value ( "|" value )*
///   value       = bareToken | quotedString
///   bareToken   = one-or-more chars excluding  , ] | : / [ " whitespace
///   quotedString= '"' chars (with \" and \\ escapes) '"'
/// </code>
///
/// v1 restrictions:
/// <list type="bullet">
/// <item>The <c>!</c> prefix on a value or segment is rejected as "reserved".</item>
/// <item>Parenthesised boolean expressions are not in v1.</item>
/// </list>
///
/// All positions in error messages are 1-based column indices within the input string.
/// </summary>
public static class PathQueryParser
{
    /// <summary>
    /// parses <paramref name="input"/> and returns a <see cref="PathQuery"/>.
    /// Throws <see cref="PathQueryParseException"/> on any syntax or v1-constraint violation.
    /// </summary>
    public static PathQuery Parse(string input)
    {
        if (string.IsNullOrEmpty(input))
            throw new PathQueryParseException(1, "path expression is empty");

        Parser parser = new Parser(input);
        return parser.ParsePath();
    }
}
