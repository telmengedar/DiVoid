using System.Text.RegularExpressions;

namespace Backend.Services.Auth;

/// <summary>
/// format of a full api key: 12 characters of [A-Z0-9], a dot and 24 characters of [A-Z0-9]
/// </summary>
public static class ApiKeyFormat {
    static readonly Regex Format = new(@"\A[A-Z0-9]{12}\.[A-Z0-9]{24}\z");

    /// <summary>
    /// determines whether a text has the format of a full api key
    /// </summary>
    /// <param name="text">text to check</param>
    /// <returns>true if the text is a well-formed full api key</returns>
    public static bool Matches(string text) => text != null && Format.IsMatch(text);
}
