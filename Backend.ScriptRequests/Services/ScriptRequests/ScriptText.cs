namespace Backend.Services.ScriptRequests;

/// <summary>The characters a free change may show.</summary>
public static class ScriptText {
    const string Punctuation = "\u00a7\u00ab\u00b0\u00bb\u2013\u2014\u2018\u2019\u201a\u201c\u201e\u2026\u2039\u203a\u20ac";

    /// <summary>Refuses a name or query holding another character than printable ASCII, tab, line break or a Latin letter up to U+00FF.</summary>
    /// <param name="text">The text, null passes.</param>
    /// <param name="what">What the text is, for the refusal.</param>
    public static void RequirePlain(string text, string what) {
        if (text != null && !text.All(Plain))
            throw new ArgumentException($"{what} may only hold printable ASCII, tab, line break and Latin letters up to U+00FF");
    }

    /// <summary>Like <see cref="RequirePlain"/> for a value or a sentence, which may also hold German punctuation and signs.</summary>
    /// <param name="text">The text, null passes.</param>
    /// <param name="what">What the text is, for the refusal.</param>
    public static void RequireProse(string text, string what) {
        if (text != null && !text.All(c => Plain(c) || Punctuation.Contains(c)))
            throw new ArgumentException(
                $"{what} may only hold printable ASCII, tab, line break, Latin letters up to U+00FF and {string.Join(' ', Punctuation.ToCharArray())}");
    }

    static bool Plain(char c) => c is >= ' ' and <= '~' or '\t' or '\n' || c is >= '\u00c0' and <= '\u00ff' and not '\u00d7' and not '\u00f7';
}
