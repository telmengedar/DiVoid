using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Pooshit.AspNetCore.Services.Errors;
using Pooshit.AspNetCore.Services.Errors.Handlers;

namespace Backend.Errors;

/// <summary>
/// maps every exception without a more specific handler to an HTTP 500 which names only the id of its log entry
/// </summary>
public class UnhandledExceptionHandler(ILogger<UnhandledExceptionHandler> logger) : ErrorHandler<Exception>(logger) {

    /// <inheritdoc />
    protected override HttpStatusCode HttpStatus(Exception exception) => HttpStatusCode.InternalServerError;

    /// <inheritdoc />
    protected override Task<ErrorResponse> GenerateResponse(Exception exception, HttpContext context) =>
        Task.FromResult(new ErrorResponse(DefaultErrorCodes.Unhandled, $"An unexpected error occurred. Error id: {context.TraceIdentifier}"));

    /// <inheritdoc />
    protected override void LogError(ILogger errorlogger, Exception error, HttpContext context) =>
        errorlogger.LogError(error, "Unhandled exception, errorId={ErrorId}", context.TraceIdentifier);
}
