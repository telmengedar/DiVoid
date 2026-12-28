using System.Data;
using System.Data.Common;
using Backend.Auth;
using Backend.Models.GoogleCloudAlerts;
using Backend.Models.Users;
using Backend.Services.GoogleCloudAlerts;
using Pooshit.AspNetCore.Services.Errors.Exceptions;

namespace Backend.Extensions.Startup;

/// <summary>Maps the address Google Cloud Monitoring posts its alerts to.</summary>
public static class GoogleCloudAlertEndpoints {
    const int MaximumBodyBytes = 64 * 1024;

    /// <summary>Maps the webhook of Google Cloud Monitoring.</summary>
    /// <param name="endpoints">The application endpoint registrations.</param>
    public static void MapGoogleCloudAlerts(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapPost("/api/alerts/google-cloud", (Func<HttpContext, Task<IResult>>)ReceiveAsync)
            .RequireAuthorization("alert").WithMetadata(new SelfAuthenticatingAttribute())
            .Produces(200).Produces(400).Produces(401).Produces(403).Produces(404).Produces(413).Produces(503);

    static async Task<IResult> ReceiveAsync(HttpContext context) {
        ILogger logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(GoogleCloudAlertEndpoints));
        string apiKeyId = context.User.FindFirst("divoid.api_key_id")?.Value;

        byte[] body = context.Request.ContentLength > MaximumBodyBytes
            ? null
            : await context.Request.Body.ToByteArray(MaximumBodyBytes, context.RequestAborted);
        if (body == null) {
            logger.LogWarning("event=alert.google-cloud.refused reason=too_large apiKeyId={ApiKeyId}", apiKeyId);
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }

        if (!GoogleCloudAlertReader.TryRead(body, out GoogleCloudAlert alert, out string refusal)) {
            logger.LogWarning("event=alert.google-cloud.refused reason={Reason} size={Size} apiKeyId={ApiKeyId}", refusal, body.Length, apiKeyId);
            return Results.BadRequest();
        }

        try {
            GoogleCloudAlertNotice? notice = await context.RequestServices.GetRequiredService<IGoogleCloudAlertService>()
                .ReceiveAsync(context.User.GetDivoidUserId(), alert, context.RequestAborted);
            logger.LogInformation("event=alert.google-cloud.received notice={Notice} apiKeyId={ApiKeyId}", notice?.ToString() ?? "none", apiKeyId);
            return Results.Ok();
        } catch (NotFoundException<GoogleCloudAlertRecipient>) {
            logger.LogWarning("event=alert.google-cloud.refused reason={Reason} size={Size} apiKeyId={ApiKeyId}", "no_recipient", body.Length, apiKeyId);
            return Results.NotFound();
        } catch (Exception exception) when (exception is NotFoundException<User> or DBConcurrencyException or InvalidDataException || IsDatabaseFailure(exception)) {
            logger.LogError(exception, "event=alert.google-cloud.failed apiKeyId={ApiKeyId}", apiKeyId);
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
    }

    static bool IsDatabaseFailure(Exception exception) {
        for (Exception current = exception; current != null; current = current.InnerException)
            if (current is DbException)
                return true;
        return false;
    }
}
