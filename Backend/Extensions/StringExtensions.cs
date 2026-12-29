using System.Globalization;
using System.Linq;
using System.Text;

namespace Backend.Extensions;

/// <summary>
/// extensions for strings
/// </summary>
public static class StringExtensions {

    /// <summary>
    /// shortens a text to at most a number of UTF-16 code units without splitting a surrogate pair
    /// </summary>
    /// <param name="text">text to shorten</param>
    /// <param name="maxLength">maximum length of the result</param>
    /// <returns>the text itself when it fits, otherwise its beginning</returns>
    public static string Truncate(this string text, int maxLength) {
        if (text.Length <= maxLength)
            return text;
        return text[..(text.SplitsSurrogatePair(maxLength) ? maxLength - 1 : maxLength)];
    }

    /// <summary>
    /// determines whether a text holds whitespace, a control character or a unicode format character
    /// </summary>
    /// <param name="text">text to examine</param>
    /// <returns>true when such a character is in the text</returns>
    public static bool HasBlankControlOrFormat(this string text) =>
        text.EnumerateRunes().Any(rune => Rune.IsWhiteSpace(rune) || Rune.IsControl(rune) ||
                                          Rune.GetUnicodeCategory(rune) == UnicodeCategory.Format);

    /// <summary>
    /// determines whether a boundary lies between the two halves of a surrogate pair
    /// </summary>
    /// <param name="text">text to examine</param>
    /// <param name="boundary">index of the first code unit behind the boundary</param>
    /// <returns>true when the boundary splits a pair</returns>
    public static bool SplitsSurrogatePair(this string text, int boundary) {
        return boundary > 0 && boundary < text.Length && char.IsHighSurrogate(text[boundary - 1]) && char.IsLowSurrogate(text[boundary]);
    }
}
