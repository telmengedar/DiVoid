using System.Net;
using Backend.Models.Slack;
using Pooshit.AspNetCore.Services.Errors;

namespace Backend.Errors.Exceptions;

/// <summary>A text which could notify somebody who is not declared.</summary>
public sealed class SlackRefusalException : MessageReplyException {
    readonly string refusedText;

    /// <summary>Creates the refusal. The message carries no part of the text, so that it may be logged.</summary>
    /// <param name="refusedText">The part of the text which caused the refusal.</param>
    public SlackRefusalException(string refusedText) : base(HttpStatusCode.BadRequest, "mention-mismatch",
        "Nothing was sent. Text starting with <! or <@ and the words @here, @channel and @everyone are refused, also inside code; " +
        "only declared users are notified. Rewrite that part and send again.") => this.refusedText = refusedText;

    /// <inheritdoc />
    public override ErrorResponse ToResponse() => new SlackRefusalError(Code, $"{Message} Refused: {refusedText}") { RefusedText = refusedText };
}
