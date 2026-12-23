using System.Net;
using Backend.Models.Slack;
using Pooshit.AspNetCore.Services.Errors;

namespace Backend.Errors.Exceptions;

/// <summary>A send or list which Slack did not confirm.</summary>
public sealed class SlackSendException : MessageReplyException {
    /// <summary>Creates the failure.</summary>
    /// <param name="status">The public HTTP status.</param>
    /// <param name="code">The stable error category.</param>
    /// <param name="text">The non-sensitive public explanation.</param>
    public SlackSendException(HttpStatusCode status, string code, string text) : base(status, code, text) { }

    /// <summary>The error code Slack answered.</summary>
    public string SlackCode { get; init; }

    /// <summary>The seconds Slack asks to wait before an explicit retry.</summary>
    public int? RetryAfter { get; init; }

    /// <inheritdoc />
    public override ErrorResponse ToResponse() => new SlackSendError(Code, Message) { SlackCode = SlackCode, RetryAfter = RetryAfter };
}
