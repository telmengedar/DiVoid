using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Backend.Errors.Exceptions;
using Backend.Models.Messages;
using Backend.Models.Teams;
using Microsoft.Teams.Apps;
using Microsoft.Teams.Apps.Schema;
using Microsoft.Teams.Apps.Schema.Entities;
using Microsoft.Teams.Core;
using Microsoft.Teams.Core.Schema;

namespace Backend.Services.Teams;

/// <summary>Builds native outbound payloads and confirms one native send, for replies, free sends and approvals.</summary>
static class TeamsOutbound {
    /// <summary>Creates a coded Teams refusal.</summary>
    /// <param name="status">The response status.</param>
    /// <param name="code">The stable error code.</param>
    /// <param name="text">The fixed description.</param>
    /// <returns>The failure to throw.</returns>
    internal static MessageReplyException SendError(HttpStatusCode status, string code, string text) => new(status, code, text);

    /// <summary>Rejects an unsupported payload shape.</summary>
    /// <param name="format">The payload format.</param>
    /// <param name="text">The markdown text.</param>
    /// <param name="card">The Adaptive Card.</param>
    internal static void ValidateContent(string format, string text, Dictionary<string, object> card) {
        if (format is not ("markdown" or "adaptiveCard") ||
            (format == "markdown" ? string.IsNullOrWhiteSpace(text) || card != null : text != null || card == null))
            throw SendError(HttpStatusCode.BadRequest, "invalid-body", "Supply one supported markdown or Adaptive Card payload.");
        if (format == "adaptiveCard" && (card.GetValueOrDefault("type") as string != "AdaptiveCard" ||
            card.GetValueOrDefault("version") is not string version || !Version.TryParse(version, out Version parsed) ||
            parsed.Major != 1 || parsed.Minor < 0 || parsed > new Version(1, 6)))
            throw SendError(HttpStatusCode.BadRequest, "invalid-body", "The card must be an AdaptiveCard object with a supported version through 1.6.");
    }

    /// <summary>Orders object keys so equal payloads serialize alike.</summary>
    /// <param name="value">The parsed JSON value.</param>
    /// <returns>The canonical value.</returns>
    internal static object Canonical(object value) {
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

    /// <summary>Builds the native activity of a markdown or Adaptive Card payload.</summary>
    /// <param name="format">The payload format.</param>
    /// <param name="text">The markdown text.</param>
    /// <param name="suppliedCard">The Adaptive Card.</param>
    /// <param name="mentions">The mention entries.</param>
    /// <param name="botId">The sending bot account.</param>
    /// <returns>The native activity.</returns>
    internal static MessageActivityInput ContentPayload(string format, string text, Dictionary<string, object> suppliedCard,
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

    /// <summary>Rejects a serialized native message over the size limit.</summary>
    /// <param name="activity">The native activity.</param>
    internal static void ValidateFinalPayload(MessageActivityInput activity) {
        try {
            if (new UTF8Encoding(false, true).GetByteCount(activity.ToJson()) > 80000)
                throw new ArgumentException("Oversized payload.");
        } catch (Exception exception) when (exception is ArgumentException or FormatException or InvalidOperationException or NotSupportedException) {
            throw SendError(HttpStatusCode.BadRequest, "invalid-body", "The serialized native message must fit within 80000 UTF-8 bytes.");
        }
    }

    /// <summary>Converts a parsed card into the node tree the SDK serializes.</summary>
    /// <param name="value">The parsed JSON value.</param>
    /// <returns>The node.</returns>
    internal static System.Text.Json.Nodes.JsonNode NativeCard(object value) => value switch {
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

    /// <summary>Attempts one native send and persists its confirmed, rejected or unknown outcome.</summary>
    /// <param name="logger">The failure logger of the sender.</param>
    /// <param name="send">The native call.</param>
    /// <param name="persist">Writes the outcome and returns the changed rows.</param>
    /// <param name="cancellationToken">The request cancellation.</param>
    /// <param name="messageId">The original inbox identifier, or zero.</param>
    /// <param name="replyId">The logical send identifier.</param>
    /// <param name="observation">The native error observation, for coded refusals.</param>
    /// <returns>The confirmed activity identifier.</returns>
    internal static async Task<string> SendNativeAsync(ILogger logger, Func<CancellationToken, Task<SendActivityResponse>> send,
        Func<TeamsReplyState, string, string, Task<long>> persist, CancellationToken cancellationToken,
        long messageId, string replyId, TeamsSendObservation observation = null) {
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        SendActivityResponse sent;
        try {
            sent = await send(timeout.Token);
        } catch (Exception exception) {
            LogFailure(logger, messageId, "send", exception, replyId);
            bool definitive = exception is ArgumentException ||
                exception is HttpRequestException { StatusCode: >= HttpStatusCode.BadRequest and < HttpStatusCode.InternalServerError };
            try {
                await persist(definitive ? TeamsReplyState.Failed : TeamsReplyState.Unknown,
                    definitive ? "connector_rejected" : "outcome_unknown", null);
            } catch (Exception persistenceFailure) when (observation != null) {
                LogFailure(logger, messageId, "receipt_persist", persistenceFailure, replyId);
                throw SendError(HttpStatusCode.BadGateway, "send-outcome-unknown", "The send receipt could not be saved. Reconcile the saved send ID; do not resend.");
            }
            if (observation != null)
                throw new MessageReplyException(HttpStatusCode.BadGateway,
                    observation.Status.HasValue ? "teams-rejected" : "send-outcome-unknown",
                    "The Teams send did not produce a confirmed receipt. Inspect its saved state before any explicit retry.") {
                    TeamsStatus = observation.Status,
                    TeamsCode = observation.Code
                };
            throw new MessageReplyException(HttpStatusCode.BadGateway,
                definitive ? "reply_failed" : "reply_outcome_unknown",
                definitive ? "The Connector definitively rejected the reply; an explicit retry is permitted." :
                    "The external reply outcome is unknown. Inspect reply status and reconcile externally; do not resend.");
        }
        if (string.IsNullOrWhiteSpace(sent?.Id)) {
            await persist(TeamsReplyState.Unknown, "outcome_unknown", null);
            throw new MessageReplyException(HttpStatusCode.BadGateway, observation == null ? "reply_outcome_unknown" : "send-outcome-unknown", "Connector confirmation is incomplete; do not resend.");
        }
        try {
            if (await persist(TeamsReplyState.Sent, null, sent.Id) != 1)
                throw new InvalidOperationException("The retained reply claim is no longer available.");
        } catch (Exception exception) {
            LogFailure(logger, messageId, "receipt_persist", exception, replyId);
            throw new MessageReplyException(HttpStatusCode.BadGateway, observation == null ? "reply_outcome_unknown" : "send-outcome-unknown",
                "The Connector accepted the reply but its local receipt could not be confirmed. Do not resend.");
        }
        return sent.Id;
    }

    /// <summary>Logs a native or receipt failure without input-bearing messages.</summary>
    /// <param name="logger">The failure logger of the sender.</param>
    /// <param name="messageId">The original inbox identifier, or zero.</param>
    /// <param name="stage">The failed stage.</param>
    /// <param name="exception">The observed failure.</param>
    /// <param name="replyId">The logical send identifier.</param>
    internal static void LogFailure(ILogger logger, long messageId, string stage, Exception exception, string replyId = null) {
        Exception[] causes = TeamsFailureDiagnostics.FailureCauses(exception).ToArray();
        int? status = causes.OfType<HttpRequestException>().Where(cause => cause.StatusCode.HasValue)
            .Select(cause => (int?)cause.StatusCode.Value).FirstOrDefault();
        if (causes.Any(TeamsFailureDiagnostics.QuotesInput)) {
            string details = string.Join("\n", causes.Select(TeamsFailureDiagnostics.MessageFreeStack));
            logger.LogError("Teams reply failure messageId={MessageId} replyId={ReplyId} stage={Stage} httpStatus={HttpStatus} exceptions={ExceptionDetails}",
                messageId, replyId, stage, status, details);
        } else
            logger.LogError(exception, "Teams reply failure messageId={MessageId} replyId={ReplyId} stage={Stage} httpStatus={HttpStatus}",
                messageId, replyId, stage, status);
    }
}
