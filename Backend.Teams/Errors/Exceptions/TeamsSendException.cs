using System.Net;
using Backend.Models.Teams;
using Pooshit.AspNetCore.Services.Errors;

namespace Backend.Errors.Exceptions;

/// <summary>A reply or send failure which reports what Teams answered.</summary>
public sealed class TeamsSendException : MessageReplyException {
    /// <summary>Creates an observed Teams failure.</summary>
    /// <param name="status">The public HTTP status.</param>
    /// <param name="code">The stable error category.</param>
    /// <param name="text">The non-sensitive public explanation.</param>
    public TeamsSendException(HttpStatusCode status, string code, string text) : base(status, code, text) { }

    /// <summary>The selected upstream failure status.</summary>
    public int? TeamsStatus { get; init; }

    /// <summary>The selected upstream error code.</summary>
    public string TeamsCode { get; init; }

    /// <inheritdoc />
    public override ErrorResponse ToResponse() => TeamsStatus.HasValue
        ? new TeamsSendError(Code, Message) { TeamsStatus = TeamsStatus, TeamsCode = TeamsCode }
        : base.ToResponse();
}
