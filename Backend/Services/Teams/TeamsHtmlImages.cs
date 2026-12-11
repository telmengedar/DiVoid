using System.Net;
using System.Text;
using Backend.Models.Messages;

namespace Backend.Services.Teams;

/// <summary>Projects image meaning and source omissions from shared bounded markup tokens.</summary>
internal static class TeamsHtmlImages {
    internal static bool ContainsImage(string html) {
        bool found = false;
        Project(html, (tag, _) => { found = true; return tag; }, false);
        return found;
    }

    internal static string Readable(string html) => WebUtility.HtmlDecode(Project(html, (tag, attributes) => {
        foreach (string name in new[] { "alt", "title", "name" })
            foreach ((string attribute, string value, int _, int _) in attributes)
                if (attribute.Equals(name, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(value))
                    return WebUtility.HtmlEncode(WebUtility.HtmlDecode(value));
        return "[image: meaning not supplied]";
    }, true));

    internal static string OmitSources(string html, string path, List<TeamsContentOmission> omissions) => Project(html, (tag, attributes) => {
        StringBuilder safe = new();
        int copied = 0;
        foreach ((string name, string _, int start, int length) in attributes) {
            if (!name.Equals("src", StringComparison.OrdinalIgnoreCase) && !name.Equals("srcset", StringComparison.OrdinalIgnoreCase))
                continue;
            safe.Append(tag, copied, start - copied);
            safe.Append(TeamsPublicText.Withhold(path + "@img." + name, "private-image-reference", omissions));
            copied = start + length;
        }
        return safe.Append(tag, copied, tag.Length - copied).ToString();
    }, false);

    static bool Space(char value) => value is ' ' or '\t' or '\n' or '\r' or '\f';

    static int TagEnd(string html, int start) {
        char quote = '\0';
        for (int index = start; index < html.Length; ++index) {
            char value = html[index];
            if (quote != '\0') {
                if (value == quote)
                    quote = '\0';
            } else if (value is '\'' or '"')
                quote = value;
            else if (value == '>')
                return index;
        }
        return -1;
    }

    static List<(string Name, string Value, int Start, int Length)> Attributes(string tag, int start) {
        List<(string Name, string Value, int Start, int Length)> attributes = new();
        int index = start;
        while (index < tag.Length - 1) {
            while (index < tag.Length - 1 && (Space(tag[index]) || tag[index] == '/'))
                ++index;
            int nameStart = index;
            while (index < tag.Length - 1 && !Space(tag[index]) && tag[index] is not ('=' or '/' or '>'))
                ++index;
            string name = tag[nameStart..index];
            while (index < tag.Length - 1 && Space(tag[index]))
                ++index;
            if (index >= tag.Length - 1 || tag[index] != '=')
                continue;
            ++index;
            while (index < tag.Length - 1 && Space(tag[index]))
                ++index;
            char quote = index < tag.Length - 1 && tag[index] is '\'' or '"' ? tag[index++] : '\0';
            int valueStart = index;
            while (index < tag.Length - 1 && (quote == '\0' ? !Space(tag[index]) : tag[index] != quote))
                ++index;
            attributes.Add((name, tag[valueStart..index], valueStart, index - valueStart));
            if (quote != '\0' && index < tag.Length - 1)
                ++index;
        }
        return attributes;
    }

    static string Project(string html, Func<string, List<(string Name, string Value, int Start, int Length)>, string> image, bool stripMarkup) {
        StringBuilder result = new();
        int copied = 0;
        while (copied < html.Length) {
            int start = html.IndexOf('<', copied);
            if (start < 0)
                break;
            result.Append(html, copied, start - copied);
            if (html.AsSpan(start).StartsWith("<!--", StringComparison.Ordinal)) {
                int commentEnd = html.IndexOf("-->", start + 4, StringComparison.Ordinal);
                copied = commentEnd < 0 ? html.Length : commentEnd + 3;
                if (!stripMarkup)
                    result.Append(html, start, copied - start);
                continue;
            }
            int nameStart = start + 1;
            if (nameStart < html.Length && html[nameStart] == '/')
                ++nameStart;
            if (nameStart >= html.Length || (!char.IsLetter(html[nameStart]) && html[nameStart] is not ('!' or '?'))) {
                result.Append('<');
                copied = start + 1;
                continue;
            }
            int end = TagEnd(html, start + 1);
            if (end < 0) {
                copied = start;
                break;
            }
            int nameEnd = start + 1;
            while (nameEnd < end && !Space(html[nameEnd]) && html[nameEnd] is not ('/' or '>'))
                ++nameEnd;
            string name = html[(start + 1)..nameEnd];
            string tag = html[start..(end + 1)];
            if (name.Equals("img", StringComparison.OrdinalIgnoreCase))
                result.Append(image(tag, Attributes(tag, nameEnd - start)));
            else if (!stripMarkup)
                result.Append(tag);
            copied = end + 1;
        }
        return result.Append(html, copied, html.Length - copied).ToString();
    }
}
