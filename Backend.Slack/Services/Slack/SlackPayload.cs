using Backend.Extensions;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Backend.Errors.Exceptions;
using Backend.Models.Messages;
using Backend.Models.Slack;
using Backend.Services.ReplyChannels;
using Microsoft.Net.Http.Headers;
using Pooshit.Json;

namespace Backend.Services.Slack;

/// <summary>Builds the finished markdown or Block Kit message of a send and refuses every undeclared notification.</summary>
static class SlackPayload {
    const int MaximumTextLength = 12000;
    const string BlockKitFormat = "blockKit";
    const string FileFormat = "file";
    const int MaximumFileNameLength = 200;
    const string Tag = "<at>((?>(?:(?!</?at>).)*))</at>";
    const string TagRemnant = @"</?at(?![\w:.-])";
    const string BroadcastWord = @"@(?<![\w-[_]]_*@|\.@)(here|channel|everyone)(?!_*[\w-[_]])";

    static readonly string[] RichTextContainers = [
        "rich_text", "rich_text_section", "rich_text_list", "rich_text_preformatted", "rich_text_quote"
    ];

    static readonly string[] RichTextElements = ["text", "link", "emoji", "color", "date", "channel", "user"];

    static readonly UTF8Encoding StrictUtf8 = new(false, true);
    const string FieldName = @"\A[A-Za-z0-9_]+\z";
    const string UnwritableInName = @"[""\\\x00-\x1F]";

    /// <summary>Renders the mention tags and checks the finished message.</summary>
    /// <param name="reply">The requested payload.</param>
    /// <returns>The <c>text</c> and <c>blocks</c> to post, or the <c>initial_comment</c> of a file.</returns>
    internal static Dictionary<string, object> Render(MessageReplyBody reply) {
        ArgumentNullException.ThrowIfNull(reply);
        if (reply.Format == FileFormat)
            return FileComment(reply);
        bool blockKit = reply.Format == BlockKitFormat;
        if (reply.File != null || (blockKit
                ? reply.Body != null || reply.Card == null
                : reply.Format is not (null or "markdown") || reply.Card != null || string.IsNullOrWhiteSpace(reply.Body)))
            throw Refused("invalid-body", "Slack takes nonblank markdown text in body, or blockKit with blocks and text in card.");
        MessageMention[] mentions = reply.Mentions ?? [];
        if (mentions.Any(mention => mention == null || string.IsNullOrWhiteSpace(mention.Name) ||
                !Regex.IsMatch(mention.Id ?? "", @"\A[UW][A-Z0-9]+\z")) ||
            mentions.GroupBy(mention => mention.Name, StringComparer.Ordinal).Any(group => group.Select(mention => mention.Id).Distinct().Count() > 1))
            throw Refused("mention-mismatch", "Every mention needs a name and a Slack user id.");
        Dictionary<string, string> ids = mentions.DistinctBy(mention => mention.Name)
            .ToDictionary(mention => mention.Name, mention => mention.Id, StringComparer.Ordinal);
        return blockKit ? BlockKit(reply.Card, ids) : Markdown(reply.Body, ids);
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
        if (reply.Format == BlockKitFormat)
            fields["card"] = Canonical(reply.Card);
        if (target != null) {
            fields["conversationId"] = target.ConversationId;
            fields["userId"] = target.UserId;
        }
        if (reply.Format == FileFormat)
            fields["file"] = new object[] { reply.File.Name, reply.File.ContentType, reply.File.Size, reply.File.Sha256 };
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Json.WriteString(fields.WithoutNullEntries()))));
    }

    /// <summary>Builds the request of <c>chat.postMessage</c>.</summary>
    /// <param name="conversationId">The conversation to post to.</param>
    /// <param name="threadTs">The thread to post into, absent for a message outside threads.</param>
    /// <param name="message">The rendered message.</param>
    /// <returns>The request fields.</returns>
    internal static Dictionary<string, object> Request(string conversationId, string threadTs, Dictionary<string, object> message) {
        Dictionary<string, object> request = new(message) { ["channel"] = conversationId };
        if (threadTs != null)
            request["thread_ts"] = threadTs;
        return request;
    }

    /// <summary>Builds the request of <c>files.completeUploadExternal</c>.</summary>
    /// <param name="delivery">The claimed send with its uploaded file and destination.</param>
    /// <param name="message">The rendered description.</param>
    /// <returns>The request fields.</returns>
    internal static Dictionary<string, object> Completion(SlackDelivery delivery, Dictionary<string, object> message) {
        Dictionary<string, object> request = new(message) {
            ["files"] = new object[] { new Dictionary<string, object> { ["id"] = delivery.FileId, ["title"] = delivery.FileName } },
            ["channel_id"] = delivery.ConversationId
        };
        if (delivery.ThreadTs != null)
            request["thread_ts"] = delivery.ThreadTs;
        return request;
    }

    /// <summary>Refuses a file description which cannot be staged.</summary>
    /// <param name="file">The declared file identity.</param>
    internal static void CheckFile(MessageFileDescriptor file) {
        if (file == null || string.IsNullOrWhiteSpace(file.Name) || file.Name.Length > MaximumFileNameLength || file.Name is "." or ".." ||
            file.Name.Any(c => char.IsControl(c) || c is '/' or '\\') ||
            !MediaTypeHeaderValue.TryParse(file.ContentType, out MediaTypeHeaderValue mime) || mime.MediaType.Value.Contains('*') ||
            file.Size <= 0 || file.Sha256?.Length != 64 || file.Sha256.Any(c => !char.IsAsciiHexDigitLower(c)))
            throw Refused("invalid-file", "Supply a basename, MIME type, positive size and lowercase SHA256.");
        if (file.Size > FileStageEnvelope.MaxFileBytes)
            throw new MessageReplyException(HttpStatusCode.RequestEntityTooLarge, "file_too_large",
                $"A file takes at most {FileStageEnvelope.MaxFileBytes} bytes.");
    }

    static Dictionary<string, object> FileComment(MessageReplyBody reply) {
        if (reply.File == null || reply.Card != null || reply.Mentions is { Length: > 0 } || reply.Body?.Length > MaximumTextLength)
            throw Refused("invalid-body", "A file takes its descriptor and an optional description of at most 12000 characters.");
        CheckFile(reply.File);
        Dictionary<string, string> nobody = new();
        Finish(reply.File.Name, nobody, false);
        Dictionary<string, object> message = new();
        if (!string.IsNullOrWhiteSpace(reply.Body))
            message["initial_comment"] = Finish(reply.Body, nobody, false);
        return message;
    }

    static Dictionary<string, object> Markdown(string body, Dictionary<string, string> ids) {
        StrictUtf8.GetByteCount(body);
        HashSet<string> used = new(StringComparer.Ordinal);
        string text = RenderTags(body, ids, used);
        if (used.Count != ids.Count)
            throw Refused("mention-mismatch", "Every supplied mention must appear in the text.");
        if (text.Length > MaximumTextLength)
            throw Refused("invalid-body", "Slack takes at most 12000 characters.");
        CheckNotifications(text, ids.Values);
        return new Dictionary<string, object> {
            ["text"] = text,
            ["blocks"] = new object[] { new Dictionary<string, object> { ["type"] = "markdown", ["text"] = text } }
        };
    }

    static Dictionary<string, object> BlockKit(Dictionary<string, object> card, Dictionary<string, string> ids) {
        if (card.Count != 2 || card.GetValueOrDefault("text") is not string text || string.IsNullOrWhiteSpace(text) ||
            card.GetValueOrDefault("blocks") is not IEnumerable<object> blocks || !blocks.Any())
            throw Refused("invalid-body", "A blockKit card takes exactly a nonempty blocks array and a nonblank text.");
        return new Dictionary<string, object> {
            ["text"] = Finish(RenderTags(text, ids, null), ids, false),
            ["blocks"] = Finish(blocks, ids, false)
        };
    }

    static object Finish(object value, Dictionary<string, string> ids, bool richText) {
        switch (value) {
            case Dictionary<string, object> fields:
                CheckNames(fields);
                string type = fields.GetValueOrDefault("type") as string;
                richText |= RichTextContainers.Contains(type);
                if (richText && !RichTextContainers.Contains(type) && !fields.Values.All(field => field is bool) &&
                    (!RichTextElements.Contains(type) || type == "user" && !ids.ContainsValue(fields.GetValueOrDefault("user_id") as string ?? "")))
                    throw SlackRefusalException.Element(type == "user" ? fields.GetValueOrDefault("user_id") as string : type ?? "untyped");
                bool notation = type is "mrkdwn" or "markdown";
                return fields.ToDictionary(field => field.Key, field => Finish(
                    notation && field.Key == "text" && field.Value is string written ? RenderTags(written, ids, null) : field.Value,
                    ids, richText));
            case IEnumerable<object> items:
                return items.Select(item => Finish(item, ids, richText)).ToArray();
            case string plain:
                StrictUtf8.GetByteCount(plain);
                if (Regex.IsMatch(plain, TagRemnant))
                    throw Refused("mention-mismatch", "Mention tags work only in card text, mrkdwn and markdown.");
                CheckNotifications(plain, ids.Values);
                return plain;
            default:
                return value;
        }
    }

    static void CheckNames(Dictionary<string, object> fields) {
        if (fields.Keys.Any(name => !Regex.IsMatch(name, FieldName)))
            throw Refused("invalid-body", "A card field name takes only letters, digits and underscores.");
        if (fields.Any(field => field.Key is "block_id" or "action_id" && field.Value is string id && Regex.IsMatch(id, UnwritableInName)))
            throw Refused("invalid-body", "block_id and action_id take no quote, backslash or control character.");
    }

    static string RenderTags(string value, Dictionary<string, string> ids, ISet<string> used) {
        if (Regex.IsMatch(Regex.Replace(value, Tag, "", RegexOptions.Singleline), TagRemnant))
            throw Refused("mention-mismatch", "Mention tags are malformed.");
        return Regex.Replace(value, Tag, match => {
            string name = match.Groups[1].Value;
            if (!ids.TryGetValue(name, out string id))
                throw Refused("mention-mismatch", "Every mention tag must have a matching entry.");
            used?.Add(name);
            return "<@" + id + ">";
        }, RegexOptions.Singleline);
    }

    static object Canonical(object value) => value switch {
        Dictionary<string, object> fields => fields.OrderBy(field => field.Key, StringComparer.Ordinal)
            .ToDictionary(field => field.Key, field => Canonical(field.Value)),
        IEnumerable<object> items => items.Select(Canonical).ToArray(),
        _ => value
    };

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
