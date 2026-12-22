using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Backend.Errors.Exceptions;
using Backend.Models.Messages;
using Backend.Models.Slack;
using Pooshit.Json;

namespace Backend.Services.Slack;

/// <summary>Builds the finished markdown message of a send and refuses every undeclared notification.</summary>
static class SlackPayload {
    const int MaximumTextLength = 12000;
    const string Tag = "<at>((?>(?:(?!</?at>).)*))</at>";
    const string TagRemnant = @"</?at(?![\w:.-])";
    const string BroadcastWord = @"@(?<![\w-[_]]_*@|\.@)(here|channel|everyone)(?!_*[\w-[_]])";

    /// <summary>Renders the mention tags and checks the finished text.</summary>
    /// <param name="reply">The requested payload.</param>
    /// <returns>The text to post.</returns>
    internal static string Render(MessageReplyBody reply) {
        ArgumentNullException.ThrowIfNull(reply);
        if (reply.Format is not (null or "markdown") || reply.Card != null || reply.File != null || string.IsNullOrWhiteSpace(reply.Body))
            throw Refused("invalid-body", "Slack takes nonblank markdown text only.");
        new UTF8Encoding(false, true).GetByteCount(reply.Body);
        MessageMention[] mentions = reply.Mentions ?? [];
        if (mentions.Any(mention => mention == null || string.IsNullOrWhiteSpace(mention.Name) ||
                !Regex.IsMatch(mention.Id ?? "", @"\A[UW][A-Z0-9]+\z")) ||
            mentions.GroupBy(mention => mention.Name, StringComparer.Ordinal).Any(group => group.Select(mention => mention.Id).Distinct().Count() > 1))
            throw Refused("mention-mismatch", "Every mention needs a name and a Slack user id.");
        Dictionary<string, string> ids = mentions.DistinctBy(mention => mention.Name)
            .ToDictionary(mention => mention.Name, mention => mention.Id, StringComparer.Ordinal);
        string remainder = Regex.Replace(reply.Body, Tag, "", RegexOptions.Singleline);
        if (Regex.IsMatch(remainder, TagRemnant))
            throw Refused("mention-mismatch", "Mention tags are malformed.");
        HashSet<string> used = new(StringComparer.Ordinal);
        string text = Regex.Replace(reply.Body, Tag, match => {
            string name = match.Groups[1].Value;
            if (!ids.TryGetValue(name, out string id))
                throw Refused("mention-mismatch", "Every mention tag must have a matching entry.");
            used.Add(name);
            return "<@" + id + ">";
        }, RegexOptions.Singleline);
        if (used.Count != ids.Count)
            throw Refused("mention-mismatch", "Every supplied mention must appear in the text.");
        if (text.Length > MaximumTextLength)
            throw Refused("invalid-body", "Slack takes at most 12000 characters.");
        CheckNotifications(text, ids.Values);
        return text;
    }

    /// <summary>Identifies the payload of one send UUID.</summary>
    /// <param name="reply">The requested payload.</param>
    /// <param name="target">The requested destination of a free send, absent for a reply.</param>
    /// <returns>The digest of the payload and, for a free send, its destination.</returns>
    internal static string Fingerprint(MessageReplyBody reply, SlackSendTarget target = null) {
        Dictionary<string, object> fields = new() {
            ["body"] = reply.Body,
            ["mentions"] = (reply.Mentions ?? []).Select(mention => new[] { mention.Id, mention.Name }).ToArray()
        };
        if (target != null) {
            fields["conversationId"] = target.ConversationId;
            fields["userId"] = target.UserId;
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Json.WriteString(fields))));
    }

    /// <summary>Builds the request of <c>chat.postMessage</c>.</summary>
    /// <param name="conversationId">The conversation to post to.</param>
    /// <param name="threadTs">The thread to post into, absent for a message outside threads.</param>
    /// <param name="text">The rendered text.</param>
    /// <returns>The request fields.</returns>
    internal static Dictionary<string, object> Request(string conversationId, string threadTs, string text) {
        Dictionary<string, object> request = new() {
            ["channel"] = conversationId,
            ["text"] = text,
            ["blocks"] = new object[] { new Dictionary<string, object> { ["type"] = "markdown", ["text"] = text } }
        };
        if (threadTs != null)
            request["thread_ts"] = threadTs;
        return request;
    }

    static void CheckNotifications(string text, IEnumerable<string> declared) {
        HashSet<string> users = declared.ToHashSet(StringComparer.Ordinal);
        Match notation = Regex.Match(text, @"<!(?!date\^)");
        if (!notation.Success)
            notation = Regex.Matches(text, "<@([^>|]*)").FirstOrDefault(match => !users.Contains(match.Groups[1].Value)) ?? Match.Empty;
        if (notation.Success)
            throw new SlackRefusalException(Regex.Match(text[notation.Index..], @"\A<[!@][\w^|.\-\[]{0,30}>?").Value);
        Match word = Regex.Match(text, BroadcastWord, RegexOptions.IgnoreCase);
        if (word.Success)
            throw new SlackRefusalException(word.Value);
    }

    static MessageReplyException Refused(string code, string text) => new(HttpStatusCode.BadRequest, code, text);
}
