namespace Backend.Services.ScriptRequests;

/// <summary>The characters a free change may show.</summary>
public static class ScriptText {

    /// <summary>Refuses text holding another character than printable ASCII, tab, line break or a Latin letter up to U+00FF.</summary>
    /// <param name="text">The text, null passes.</param>
    /// <param name="what">What the text is, for the refusal.</param>
    public static void Require(string text, string what) {
        if (text != null && !text.All(c => c is >= ' ' and <= '~' or '\t' or '\n' || c is >= '\u00c0' and <= '\u00ff' and not '\u00d7' and not '\u00f7'))
            throw new ArgumentException($"{what} may only hold printable ASCII, tab, line break and Latin letters up to U+00FF");
    }
}
