using System.Net;
using Backend.Errors.Exceptions;
using Pooshit.AspNetCore.Services.Errors;
using Pooshit.AspNetCore.Services.Errors.Handlers;

namespace Backend.Errors;

/// <summary>
/// maps <see cref="DatabaseBusyException"/> to HTTP 503 with <c>code=database_busy</c>
/// </summary>
public class DatabaseBusyExceptionHandler(ILogger<DatabaseBusyExceptionHandler> logger) : ErrorHandler<DatabaseBusyException>(logger) {

    /// <inheritdoc />
    protected override HttpStatusCode HttpStatus(DatabaseBusyException exception) => HttpStatusCode.ServiceUnavailable;

    /// <inheritdoc />
    protected override Task<ErrorResponse> GenerateResponse(DatabaseBusyException exception, HttpContext context) =>
        Task.FromResult(new ErrorResponse("database_busy", exception.Message));

    /// <inheritdoc />
    protected override void LogError(ILogger errorlogger, DatabaseBusyException error, HttpContext context) =>
        errorlogger.LogError(error, "{Message}", error.Message);
}
