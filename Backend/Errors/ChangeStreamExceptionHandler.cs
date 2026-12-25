using System.Net;
using Backend.Errors.Exceptions;
using Pooshit.AspNetCore.Services.Errors;
using Pooshit.AspNetCore.Services.Errors.Handlers;

namespace Backend.Errors;

/// <summary>Maps change-stream registration failures to fixed public errors.</summary>
/// <param name="logger">The ordinary error logger.</param>
public sealed class ChangeStreamExceptionHandler(ILogger<ChangeStreamExceptionHandler> logger) : ErrorHandler<ChangeStreamException>(logger) {
    /// <inheritdoc />
    protected override HttpStatusCode HttpStatus(ChangeStreamException exception) => exception.Status;

    /// <inheritdoc />
    protected override Task<ErrorResponse> GenerateResponse(ChangeStreamException exception, HttpContext context) =>
        Task.FromResult(new ErrorResponse(exception.Code, exception.Message));
}
