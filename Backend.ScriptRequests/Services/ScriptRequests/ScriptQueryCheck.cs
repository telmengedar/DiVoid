using System.Text.RegularExpressions;

namespace Backend.Services.ScriptRequests;

/// <summary>Refuses a query which a person can not read whole or which does not read.</summary>
public static class ScriptQueryCheck {
    const int MaximumLength = 2000;
    const int MaximumLines = 60;
    static readonly Regex Reading = new(@"^\s*(SELECT|WITH)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Checks a reading query.</summary>
    /// <param name="query">The query as asked for.</param>
    /// <returns>The query to freeze.</returns>
    public static string Freeze(string query) {
        if (query == null || !Reading.IsMatch(query))
            throw new ArgumentException("A reading query begins with SELECT or WITH");
        if (query.Length > MaximumLength)
            throw new ArgumentException($"A query must not exceed {MaximumLength} characters");
        if (query.Split('\n').Length > MaximumLines)
            throw new ArgumentException($"A query must not exceed {MaximumLines} lines");
        if (query.Contains("--") || query.Contains("/*"))
            throw new ArgumentException("A query must not hold a comment, also not inside a text value");
        ScriptText.RequirePlain(query, "The query");
        return query;
    }
}
