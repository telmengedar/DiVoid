using Microsoft.AspNetCore.Http;

namespace Backend.Errors;

/// <summary>
/// turns a failure caused by unstorable text into a bad parameter of the request
/// </summary>
public class UnstorableTextMiddleware(RequestDelegate next) {

    /// <summary>
    /// runs the rest of the pipeline
    /// </summary>
    /// <param name="context">request being processed</param>
    public async Task InvokeAsync(HttpContext context) {
        try {
            await next(context);
        } catch (Exception exception) when (UnstorableText.Describe(exception) is { } reason) {
            throw new ArgumentException(reason, exception);
        }
    }
}
