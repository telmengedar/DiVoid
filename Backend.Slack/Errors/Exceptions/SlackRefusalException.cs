using System.Net;
using Backend.Models.Slack;
using Pooshit.AspNetCore.Services.Errors;

namespace Backend.Errors.Exceptions;

/// <summary>A text or element which could notify somebody who is not declared.</summary>
public sealed class SlackRefusalException : MessageReplyException {
    const string NotationRefused =
        "Nothing was sent. Text starting with <! or <@ and the words @here, @channel and @everyone are refused, also inside code; " +
        "only declared users are notified. Rewrite that part and send again.";
    const string ElementRefused =
        "Nothing was sent. Rich text takes only the elements text, link, emoji, color, date, channel and declared users. " +
        "Rewrite that part and send again.";
    const int MaximumElementLength = 40;
    readonly string refusedText;

    /// <summary>Creates the refusal of a part of a text. The message carries no part of the text, so that it may be logged.</summary>
    /// <param name="refusedText">The part of the text which caused the refusal.</param>
    public SlackRefusalException(string refusedText) : this(refusedText, NotationRefused) { }

    SlackRefusalException(string refusedText, string reason) : base(HttpStatusCode.BadRequest, "mention-mismatch", reason) =>
        this.refusedText = refusedText;

    /// <summary>Creates the refusal of a rich text element.</summary>
    /// <param name="element">The element type or the undeclared user.</param>
    /// <returns>The refusal.</returns>
    public static SlackRefusalException Element(string element) => new(
        element?.Length > MaximumElementLength ? element[..MaximumElementLength] : element ?? "user", ElementRefused);

    /// <inheritdoc />
    public override ErrorResponse ToResponse() => new SlackRefusalError(Code, $"{Message} Refused: {refusedText}") { RefusedText = refusedText };
}
