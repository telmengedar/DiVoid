using System.Net;
using Backend.Errors.Exceptions;
using Pooshit.AspNetCore.Services.Errors;
using Pooshit.AspNetCore.Services.Errors.Handlers;

namespace Backend.Errors;

/// <summary>
/// records a request its caller abandoned as neither a failed lookup nor an unhandled error
/// </summary>
public class CallerGoneExceptionHandler(ILogger<CallerGoneExceptionHandler> logger) : ErrorHandler<CallerGoneException>(logger) {

    /// <inheritdoc />
    protected override HttpStatusCode HttpStatus(CallerGoneException exception) => (HttpStatusCode)499;

    /// <inheritdoc />
    protected override Task<ErrorResponse> GenerateResponse(CallerGoneException exception, HttpContext context) =>
        Task.FromResult(new ErrorResponse("request_abandoned", exception.Message));

    /// <inheritdoc />
    protected override void LogError(ILogger errorlogger, CallerGoneException error, HttpContext context) =>
        errorlogger.LogInformation("event=request.abandoned path={Path}", context.Request.Path);
}
