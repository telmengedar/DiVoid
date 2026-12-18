using System.Net.Http.Headers;

namespace Backend.Services.Teams;

/// <summary>Classifies bounded provider headers into safe failure facts.</summary>
internal static class TeamsFileFailureHeaders {
    /// <summary>Returns a single normalized nonempty correlation GUID.</summary>
    internal static string Correlation(HttpResponseHeaders headers, string name) {
        if (!headers.NonValidated.TryGetValues(name, out HeaderStringValues values)) return null;
        using IEnumerator<string> items = values.GetEnumerator();
        if (!items.MoveNext()) return null;
        string value = items.Current;
        if (items.MoveNext() || value.Length is not (32 or 36) || value.Any(character => !char.IsAsciiHexDigit(character) && character != '-') ||
            !Guid.TryParseExact(value, value.Length == 36 ? "D" : "N", out Guid id) || id == Guid.Empty) return null;
        return id.ToString("D");
    }

    /// <summary>Classifies a bounded Bearer challenge without exposing provider text.</summary>
    internal static string Challenge(HttpResponseHeaders headers) {
        if (!headers.NonValidated.TryGetValues("WWW-Authenticate", out HeaderStringValues values)) return "absent";
        int count = 0, length = 0;
        string result = null;
        foreach (string value in values) {
            if (++count > 8 || value.Length > 4096 - length) return "unknown";
            length += value.Length;
            if (!AuthenticationHeaderValue.TryParse(value, out AuthenticationHeaderValue challenge)) return "unknown";
            if (!challenge.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase)) continue;
            if (result != null || !Parameters(challenge.Parameter, out string error)) return "unknown";
            result = error switch {
                "invalid_token" => "invalid-token", "invalid_request" => "invalid-request",
                "insufficient_scope" => "insufficient-scope", _ => "bearer-other"
            };
        }
        return result ?? "unknown";
    }

    static bool Token(char value) => char.IsAsciiLetterOrDigit(value) || "!#$%&'*+-.^_`|~".Contains(value);

    static void Whitespace(string text, ref int index) {
        while (index < text.Length && text[index] is ' ' or '\t') index++;
    }

    static bool Parameters(string text, out string error) {
        error = null;
        if (string.IsNullOrEmpty(text)) return true;
        int index = 0;
        bool seenError = false;
        while (index < text.Length) {
            Whitespace(text, ref index);
            int start = index;
            while (index < text.Length && Token(text[index])) index++;
            if (index == start) return false;
            bool isError = text.AsSpan(start, index - start).Equals("error", StringComparison.OrdinalIgnoreCase);
            Whitespace(text, ref index);
            if (index == text.Length || text[index++] != '=') return false;
            Whitespace(text, ref index);
            string value;
            if (index < text.Length && text[index] == '"') {
                index++;
                System.Text.StringBuilder decoded = new();
                bool closed = false;
                while (index < text.Length) {
                    char character = text[index++];
                    if (character == '"') { closed = true; break; }
                    if (character == '\\') {
                        if (index == text.Length) return false;
                        character = text[index++];
                    }
                    if (character < 32 && character != '\t' || character == 127) return false;
                    if (isError) decoded.Append(character);
                }
                if (!closed) return false;
                value = isError ? decoded.ToString() : null;
            } else {
                start = index;
                while (index < text.Length && Token(text[index])) index++;
                if (index == start) return false;
                value = isError ? text[start..index] : null;
            }
            if (isError) {
                if (seenError) return false;
                seenError = true;
                error = value;
            }
            Whitespace(text, ref index);
            if (index == text.Length) return true;
            if (text[index++] != ',' || index == text.Length) return false;
        }
        return false;
    }
}
