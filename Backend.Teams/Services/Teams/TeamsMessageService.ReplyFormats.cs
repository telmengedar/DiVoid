using System.Net;
using System.Text;
using Backend.Models.Messages;
using Microsoft.Teams.Apps;
using Microsoft.Teams.Core.Schema;
using Pooshit.Json;

namespace Backend.Services.Teams;

/// <summary>Builds and identifies legacy and explicitly formatted original-origin replies.</summary>
public sealed partial class TeamsMessageService {
    static bool FormattedReply(MessageReplyBody reply) => reply.Format != null || reply.Card != null || reply.Mentions != null;

    static string ReplyHash(MessageReplyBody reply) {
        ArgumentNullException.ThrowIfNull(reply);
        if (reply.File != null) throw SendError(HttpStatusCode.BadRequest, "invalid-body", "A staged file requires a file UUID operation.");
        string body = reply.Body;
        if (!FormattedReply(reply)) {
            if (string.IsNullOrWhiteSpace(body) || new UTF8Encoding(false, true).GetByteCount(body) > 16 * 1024)
                throw new ArgumentException("A reply must contain nonblank text of at most 16 KiB UTF-8.", nameof(body));
            return Digest(body);
        }
        string format = reply.Format ?? "markdown";
        ValidateContent(format, body, reply.Card);
        Dictionary<string, object> fields = new() {
            ["format"] = format, ["body"] = body, ["card"] = reply.Card,
            ["mentions"] = reply.Mentions?.Select(mention => mention == null ? null : new Dictionary<string, object> {
                ["id"] = mention.Id, ["name"] = mention.Name }).ToArray()
        };
        return Digest("teams-reply-payload/v1", Json.WriteString(Canonical(fields)));
    }

    static MessageActivityInput ReplyPayload(TeamsMessageOrigin origin, MessageReplyBody reply) {
        bool formatted = FormattedReply(reply);
        MessageActivityInput activity = formatted
            ? ContentPayload(reply.Format ?? "markdown", reply.Body, reply.Card, reply.Mentions, origin.BotId)
            : new MessageActivityInput { Text = reply.Body };
        activity.ReplyToId = origin.ActivityId;
        activity.Recipient = new ChannelAccount { Id = origin.SenderId };
        if (formatted)
            ValidateFinalPayload(activity);
        else
            activity.Properties["from"] = new ChannelAccount { Id = origin.BotId };
        return activity;
    }
}
