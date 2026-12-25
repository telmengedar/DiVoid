using System.Net;
using Backend.Errors.Exceptions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Pooshit.AspNetCore.Services.Errors;
using Pooshit.AspNetCore.Services.Errors.Handlers;

namespace Backend.Errors;

/// <summary>
/// maps <see cref="AuthenticationUnavailableException"/> to HTTP 503 with <c>code=authorization_unavailable</c>
/// </summary>
public class AuthenticationUnavailableExceptionHandler : ErrorHandler<AuthenticationUnavailableException> {
    /// <summary>
    /// creates a new <see cref="AuthenticationUnavailableExceptionHandler"/>
    /// </summary>
    /// <param name="logger">access to logging</param>
    public AuthenticationUnavailableExceptionHandler(ILogger<AuthenticationUnavailableExceptionHandler> logger) : base(logger) { }

    /// <inheritdoc />
    protected override HttpStatusCode HttpStatus(AuthenticationUnavailableException exception) => HttpStatusCode.ServiceUnavailable;

    /// <inheritdoc />
    protected override Task<ErrorResponse> GenerateResponse(AuthenticationUnavailableException exception, HttpContext context) =>
        Task.FromResult(new ErrorResponse("authorization_unavailable", exception.Message));
}
