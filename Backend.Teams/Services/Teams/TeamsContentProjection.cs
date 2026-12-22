using static Backend.Services.Teams.TeamsPublicText;
using System.Text;
using Backend.Models.Messages;
using Pooshit.Json;

namespace Backend.Services.Teams;

/// <summary>Projects retained activity bytes into content without private routes, capabilities or credentials.</summary>
static class TeamsContentProjection {
    /// <summary>Parses one retained activity body.</summary>
    /// <param name="raw">The exact UTF8 body.</param>
    /// <returns>The top-level fields.</returns>
    internal static Dictionary<string, object> ActivityFields(byte[] raw) => Json.Read<Dictionary<string, object>>(new UTF8Encoding(false, true).GetString(raw));

    static string Pointer(string path, string field) => path + "/" + field.Replace("~", "~0").Replace("/", "~1");

    /// <summary>Withholds private values of one parsed node.</summary>
    /// <param name="value">The parsed value.</param>
    /// <param name="path">Its JSON pointer.</param>
    /// <param name="omissions">Receives every withheld path.</param>
    /// <param name="signIn">Whether sign-in proofs are withheld.</param>
    /// <returns>The safe value.</returns>
    internal static object PublicContent(object value, string path, List<TeamsContentOmission> omissions, bool signIn) {
        if (value is Dictionary<string, object> fields) {
            Dictionary<string, object> result = new();
            foreach (KeyValuePair<string, object> field in fields) {
                string child = Pointer(path, field.Key);
                bool route = path.Length == 0 && field.Key.Equals("serviceUrl", StringComparison.OrdinalIgnoreCase);
                bool capability = (path.StartsWith("/attachments/", StringComparison.Ordinal) || path.StartsWith("/value/uploadInfo", StringComparison.Ordinal)) && new[] { "contentUrl", "downloadUrl", "uploadUrl", "thumbnailUrl" }.Contains(field.Key, StringComparer.OrdinalIgnoreCase);
                bool embeddedBytes = path.StartsWith("/attachments/", StringComparison.Ordinal) && path.EndsWith("/content", StringComparison.Ordinal) &&
                    fields.GetValueOrDefault("encoding") as string == "base64" && field.Key == "data";
                bool credential = new[] { "authorization", "accessToken", "refreshToken", "clientSecret" }.Contains(field.Key, StringComparer.OrdinalIgnoreCase);
                bool signInState = signIn && path == "/value" &&
                    new[] { "token", "state", "verificationCode", "code" }.Contains(field.Key, StringComparer.OrdinalIgnoreCase);
                result[field.Key] = route || capability || credential || signInState || embeddedBytes
                    ? Withhold(child, embeddedBytes ? "private-file-bytes" : credential || signInState ? "private-credential-or-proof" : "private-route-or-file-capability", omissions)
                    : PublicContent(field.Value, child, omissions, signIn);
            }
            return result;
        }
        if (value is IEnumerable<object> items && value is not string)
            return items.Select((item, index) => PublicContent(item, Pointer(path, index.ToString(System.Globalization.CultureInfo.InvariantCulture)), omissions, signIn)).ToArray();
        return value is string text ? PublicText(text, path, omissions) : value;
    }

    /// <summary>Reads the safe content of a retained body.</summary>
    /// <param name="raw">The exact UTF8 body.</param>
    /// <param name="omissions">The withheld paths.</param>
    /// <returns>The safe fields.</returns>
    internal static Dictionary<string, object> ContentView(byte[] raw, out TeamsContentOmission[] omissions) {
        List<TeamsContentOmission> paths = new();
        Dictionary<string, object> fields = ActivityFields(raw);
        bool signIn = fields.GetValueOrDefault("type") as string == "invoke" &&
            (fields.GetValueOrDefault("name") as string)?.StartsWith("signin/", StringComparison.OrdinalIgnoreCase) == true;
        Dictionary<string, object> content = (Dictionary<string, object>)PublicContent(fields, "", paths, signIn);
        if (fields.GetValueOrDefault("type") as string == "invoke" && fields.GetValueOrDefault("name") as string == "fileConsent/invoke" &&
            content.GetValueOrDefault("value") is Dictionary<string, object> consent && consent.ContainsKey("context"))
            consent["context"] = Withhold("/value/context", "private-file-consent-correlation", paths);
        if (content.GetValueOrDefault("attachments") is IEnumerable<object> attachments) {
            int index = 0;
            foreach (object attachment in attachments) {
                if (attachment is Dictionary<string, object> descriptor && descriptor.GetValueOrDefault("contentType") as string == "application/vnd.microsoft.teams.card.file.consent" &&
                    descriptor.GetValueOrDefault("content") is Dictionary<string, object> consentCard)
                    foreach (string field in new[] { "acceptContext", "declineContext" })
                        if (consentCard.ContainsKey(field)) consentCard[field] = Withhold($"/attachments/{index}/content/{field}", "private-file-consent-correlation", paths);
                ++index;
            }
        }
        omissions = paths.ToArray();
        return content;
    }

    static bool IsRichText(Dictionary<string, object> content, string text) =>
        content.GetValueOrDefault("textFormat") as string is "xml" or "html" || TeamsHtmlImages.ContainsImage(text);

    /// <summary>Renders the supplied text and HTML as readable text.</summary>
    /// <param name="content">The safe fields.</param>
    /// <returns>The readable text.</returns>
    internal static string ReadableContent(Dictionary<string, object> content) {
        string text = content.GetValueOrDefault("text") as string ?? "";
        StringBuilder readable = new(IsRichText(content, text) ? TeamsHtmlImages.Readable(text) : text);
        if (content.GetValueOrDefault("attachments") is IEnumerable<object> attachments)
            foreach (object attachment in attachments)
                if (attachment is Dictionary<string, object> fields && fields.GetValueOrDefault("contentType") as string == "text/html" && fields.GetValueOrDefault("content") is string html)
                    readable.Append("\n\nSupplied HTML representation:\n").Append(TeamsHtmlImages.Readable(html));
        return readable.ToString();
    }
}
