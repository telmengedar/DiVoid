using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Backend.Errors.Exceptions;
using Backend.Models.Teams;
using Microsoft.Teams.Apps;
using Microsoft.Teams.Apps.Schema;
using Microsoft.Teams.Apps.Schema.Entities;
using Microsoft.Teams.Core.Schema;
using Pooshit.Json;

namespace Backend.Services.Teams;

/// <summary>Validates and constructs native free-send payloads.</summary>
public sealed partial class TeamsMessageService {
    static MessageReplyException SendError(HttpStatusCode status, string code, string text) => new(status, code, text);

    static string ValidateSend(TeamsSendRequest request) {
        if (request == null || !Guid.TryParse(request.SendId, out Guid sendId) || sendId.ToString("D")[14] != '4' || "89ab".IndexOf(sendId.ToString("D")[19]) < 0 || sendId == Guid.Empty ||
            request.Target == null || string.IsNullOrWhiteSpace(request.Target.ConversationId) == string.IsNullOrWhiteSpace(request.Target.UserId) ||
            (request.Target.ConversationId != null && string.IsNullOrWhiteSpace(request.Target.ConversationId)) ||
            (request.Target.UserId != null && string.IsNullOrWhiteSpace(request.Target.UserId)) ||
            (request.ThreadRootActivityId != null && string.IsNullOrWhiteSpace(request.ThreadRootActivityId)))
            throw SendError(HttpStatusCode.BadRequest, "invalid-body", "Supply a UUIDv4, one known target and one supported payload.");
        if (request.File != null) throw SendError(HttpStatusCode.BadRequest, "invalid-body", "A staged file requires format=file.");
        ValidateContent(request.Format, request.Text, request.Card);
        Dictionary<string, object> fields = Json.Read<Dictionary<string, object>>(Json.WriteString(request));
        fields.Remove(nameof(TeamsSendRequest.SendId));
        return Digest(Json.WriteString(Canonical(fields)));
    }

    static void ValidateContent(string format, string text, Dictionary<string, object> card) {
        if (format is not ("markdown" or "adaptiveCard") ||
            (format == "markdown" ? string.IsNullOrWhiteSpace(text) || card != null : text != null || card == null))
            throw SendError(HttpStatusCode.BadRequest, "invalid-body", "Supply one supported markdown or Adaptive Card payload.");
        if (format == "adaptiveCard" && (card.GetValueOrDefault("type") as string != "AdaptiveCard" ||
            card.GetValueOrDefault("version") is not string version || !Version.TryParse(version, out Version parsed) ||
            parsed.Major != 1 || parsed.Minor < 0 || parsed > new Version(1, 6)))
            throw SendError(HttpStatusCode.BadRequest, "invalid-body", "The card must be an AdaptiveCard object with a supported version through 1.6.");
    }

    static object Canonical(object value) {
        if (value is Dictionary<string, object> fields)
            return fields.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToDictionary(pair => pair.Key, pair => Canonical(pair.Value));
        if (value is IEnumerable<object> items && value is not string)
            return items.Select(Canonical).ToArray();
        return value;
    }

    static IEnumerable<string> CardText(object value) {
        if (value is Dictionary<string, object> fields) {
            if (fields.GetValueOrDefault("type") as string == "TextBlock" && fields.GetValueOrDefault("text") is string text)
                yield return text;
            foreach (object nested in fields.Values)
                foreach (string child in CardText(nested))
                    yield return child;
        } else if (value is IEnumerable<object> items && value is not string)
            foreach (object nested in items)
                foreach (string child in CardText(nested))
                    yield return child;
    }

    static MessageActivityInput SendPayload(TeamsSendRequest request, TeamsSend route) {
        MessageActivityInput activity = ContentPayload(request.Format, request.Text, request.Card, request.Mentions, route.BotId);
        ValidateFinalPayload(activity);
        return activity;
    }

    static MessageActivityInput ContentPayload(string format, string text, Dictionary<string, object> suppliedCard,
        TeamsSendMention[] mentions, string botId) {
        Dictionary<string, object> card = suppliedCard == null ? null : (Dictionary<string, object>)Canonical(suppliedCard);
        TeamsSendMention[] supplied = mentions ?? [];
        if (supplied.Any(mention => mention == null || string.IsNullOrWhiteSpace(mention.Id) || string.IsNullOrWhiteSpace(mention.Name)) ||
            supplied.GroupBy(mention => mention.Name, StringComparer.Ordinal).Any(group => group.Select(mention => mention.Id).Distinct().Count() > 1) ||
            supplied.GroupBy(mention => mention.Id, StringComparer.Ordinal).Any(group => group.Select(mention => mention.Name).Distinct().Count() > 1))
            throw SendError(HttpStatusCode.BadRequest, "mention-mismatch", "Mention labels and identities must match the supplied tags.");
        Dictionary<string, TeamsSendMention> names = supplied.DistinctBy(mention => mention.Name).ToDictionary(mention => mention.Name, StringComparer.Ordinal);
        HashSet<string> used = new(StringComparer.Ordinal);
        List<MentionEntity> entities = new();
        foreach (string contentText in format == "markdown" ? new[] { text } : CardText(card)) {
            MatchCollection matches = Regex.Matches(contentText, "<at>(.*?)</at>", RegexOptions.Singleline | RegexOptions.CultureInvariant);
            string remainder = Regex.Replace(contentText, "<at>(.*?)</at>", "", RegexOptions.Singleline | RegexOptions.CultureInvariant);
            if (remainder.Contains("<at", StringComparison.Ordinal) || remainder.Contains("</at", StringComparison.Ordinal))
                throw SendError(HttpStatusCode.BadRequest, "mention-mismatch", "Mention tags are malformed.");
            foreach (Match match in matches) {
                string name = match.Groups[1].Value;
                if (!names.TryGetValue(name, out TeamsSendMention mention))
                    throw SendError(HttpStatusCode.BadRequest, "mention-mismatch", "Every mention tag must have a matching entry.");
                used.Add(name);
                entities.Add(new MentionEntity(new ChannelAccount { Id = mention.Id, Name = mention.Name }, match.Value));
            }
        }
        if (used.Count != names.Count)
            throw SendError(HttpStatusCode.BadRequest, "mention-mismatch", "Every supplied mention must appear in the payload.");
        MessageActivityInput activity = new();
        activity.Properties["from"] = new ChannelAccount { Id = botId };
        if (format == "markdown") {
            activity.Text = text;
            activity.TextFormat = TextFormats.ExtendedMarkdown;
            if (entities.Count > 0)
                activity.Entities = new EntityList();
            foreach (MentionEntity entity in entities)
                activity.Entities.Add(entity);
        } else {
            Dictionary<string, object> teams = card.GetValueOrDefault("msteams") as Dictionary<string, object> ?? new();
            teams["entities"] = entities.Select(entity => new Dictionary<string, object> { ["type"] = "mention", ["mentioned"] = new Dictionary<string, object> { ["id"] = entity.Mentioned.Id, ["name"] = entity.Mentioned.Name }, ["text"] = entity.Text }).ToArray();
            card["msteams"] = teams;
            activity.Attachments = [new TeamsAttachment {
                ContentType = new AttachmentContentType("application/vnd.microsoft.card.adaptive"), Content = NativeCard(card)
            }];
        }
        return activity;
    }

    static void ValidateFinalPayload(MessageActivityInput activity) {
        try {
            if (new UTF8Encoding(false, true).GetByteCount(activity.ToJson()) > 80000)
                throw new ArgumentException("Oversized payload.");
        } catch (Exception exception) when (exception is ArgumentException or FormatException or InvalidOperationException or NotSupportedException) {
            throw SendError(HttpStatusCode.BadRequest, "invalid-body", "The serialized native message must fit within 80000 UTF-8 bytes.");
        }
    }

    static System.Text.Json.Nodes.JsonNode NativeCard(object value) => value switch {
        null => null,
        Dictionary<string, object> fields => new System.Text.Json.Nodes.JsonObject(fields.Select(pair =>
            new KeyValuePair<string, System.Text.Json.Nodes.JsonNode>(pair.Key, NativeCard(pair.Value)))),
        IEnumerable<object> items => new System.Text.Json.Nodes.JsonArray(items.Select(NativeCard).ToArray()),
        string text => System.Text.Json.Nodes.JsonValue.Create(text),
        bool flag => System.Text.Json.Nodes.JsonValue.Create(flag),
        long number => System.Text.Json.Nodes.JsonValue.Create(number),
        int number => System.Text.Json.Nodes.JsonValue.Create(number),
        double number => System.Text.Json.Nodes.JsonValue.Create(number),
        decimal number => System.Text.Json.Nodes.JsonValue.Create(number),
        _ => throw SendError(HttpStatusCode.BadRequest, "invalid-body", "The card contains an unsupported JSON value.")
    };

}
