using System.Net;
using System.Text.RegularExpressions;
using Backend.Models.Messages;

namespace Backend.Services.Teams;

/// <summary>Projects supplied Teams text without known private capability references.</summary>
internal static class TeamsPublicText {
    internal static string Label(string text) => text == null ? null : PublicText(text, "", new List<TeamsContentOmission>());

    internal static string Withhold(string path, string reason, List<TeamsContentOmission> omissions) {
        const string replacement = "[private capability withheld]";
        omissions.Add(new TeamsContentOmission { Path = path, Reason = reason, Replacement = replacement });
        return replacement;
    }

    internal static string PublicText(string text, string path, List<TeamsContentOmission> omissions) {
        string safe = Regex.Replace(text, @"(<img\b[^>]*?\s)(src|srcset)\s*=\s*(?:""[^""]*""|'[^']*'|[^\s>]+)", match =>
            match.Groups[1].Value + match.Groups[2].Value + "=\"" + Withhold(path + "@img." + match.Groups[2].Value, "private-image-reference", omissions) + "\"",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return Regex.Replace(safe, @"https?://[^\s<>""']+", match => {
            string url = Uri.UnescapeDataString(WebUtility.HtmlDecode(match.Value));
            return (Uri.TryCreate(url, UriKind.Absolute, out Uri parsed) && !string.IsNullOrEmpty(parsed.UserInfo)) || Regex.IsMatch(url, @"[?&#](?:sig|signature|token|access_token|auth|tempauth|sastoken)=", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
                ? Withhold(path, "capability-url", omissions) : match.Value;
        }, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

}
