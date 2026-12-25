using System.Data.Common;
using System.Text;
using Backend.Auth;
using Backend.Errors;
using Backend.Services.Slack;
using Microsoft.AspNetCore.WebUtilities;
using Pooshit.Json;

namespace Backend.Extensions.Startup;

/// <summary>Maps the endpoints Slack calls, which authenticate by the request signature alone.</summary>
public static class SlackEndpoints {
    const int MaximumBodyBytes = 1024 * 1024;

    /// <summary>Maps the Events API endpoint.</summary>
    /// <param name="endpoints">The application endpoint registrations.</param>
    public static void MapSlackEvents(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapSigned("/api/slack/events", ReceiveEventAsync);

    /// <summary>Maps the endpoint Slack posts clicks to.</summary>
    /// <param name="endpoints">The application endpoint registrations.</param>
    public static void MapSlackInteractions(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapSigned("/api/slack/interactions", ReceiveInteractionAsync);

    static void MapSigned(this IEndpointRouteBuilder endpoints, string route, Func<HttpContext, Task<IResult>> receive) =>
        endpoints.MapPost(route, receive)
            .AllowAnonymous().WithMetadata(new SelfAuthenticatingAttribute())
            .Produces(200).Produces(400).Produces(401).Produces(413).Produces(503);

    static async Task<IResult> ReceiveEventAsync(HttpContext context) {
        (IResult refusal, string text) = await ReadSigned(context);
        if (refusal != null)
            return refusal;
        if (!TryRead(text, out Dictionary<string, object> request))
            return Results.BadRequest();
        switch (request?.GetValueOrDefault("type")) {
            case "url_verification":
                return Results.Text(Json.WriteString(new Dictionary<string, object> { ["challenge"] = request.GetValueOrDefault("challenge") }),
                    "application/json");
            case not "event_callback":
                return Results.Ok();
        }
        return await Settle(context, ingest => ingest.ReceiveAsync(request, text, context.RequestAborted));
    }

    static async Task<IResult> ReceiveInteractionAsync(HttpContext context) {
        (IResult refusal, string text) = await ReadSigned(context);
        if (refusal != null)
            return refusal;
        string payload = QueryHelpers.ParseQuery(text).GetValueOrDefault("payload");
        if (!TryRead(payload, out Dictionary<string, object> request) || request == null)
            return Results.BadRequest();
        return await Settle(context, ingest => ingest.ReceiveInteractionAsync(request, payload, context.RequestAborted));
    }

    static async Task<(IResult, string)> ReadSigned(HttpContext context) {
        byte[] body = await ReadBody(context);
        if (body == null)
            return (Results.StatusCode(StatusCodes.Status413PayloadTooLarge), null);
        SlackOptions options = context.RequestServices.GetRequiredService<SlackOptions>();
        if (!SlackRequestSignature.IsValid(options.SigningSecret, context.Request.Headers["X-Slack-Request-Timestamp"],
                context.Request.Headers["X-Slack-Signature"], body, DateTimeOffset.UtcNow.ToUnixTimeSeconds()))
            return (Results.StatusCode(StatusCodes.Status401Unauthorized), null);
        try {
            return (null, new UTF8Encoding(false, true).GetString(body));
        } catch (ArgumentException) {
            return (Results.BadRequest(), null);
        }
    }

    static bool TryRead(string json, out Dictionary<string, object> fields) {
        try {
            fields = Json.Read<Dictionary<string, object>>(json);
            return true;
        } catch (Exception exception) when (exception is ArgumentException or FormatException or InvalidOperationException or InvalidCastException) {
            fields = null;
            return false;
        }
    }

    static async Task<IResult> Settle(HttpContext context, Func<ISlackIngestService, Task<bool>> receive) {
        try {
            bool settled = await receive(context.RequestServices.GetRequiredService<ISlackIngestService>());
            return settled ? Results.Ok() : Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        } catch (Exception exception) when (IsDatabaseFailure(exception) && UnstorableText.Describe(exception) == null) {
            context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(SlackEndpoints))
                .LogError(exception, "event=slack.database.failed");
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
    }

    static bool IsDatabaseFailure(Exception exception) {
        for (Exception current = exception; current != null; current = current.InnerException)
            if (current is DbException)
                return true;
        return false;
    }

    static async Task<byte[]> ReadBody(HttpContext context) {
        if (context.Request.ContentLength > MaximumBodyBytes)
            return null;
        using MemoryStream body = new();
        byte[] buffer = new byte[8192];
        int read;
        while ((read = await context.Request.Body.ReadAsync(buffer, context.RequestAborted)) != 0) {
            if (body.Length + read > MaximumBodyBytes)
                return null;
            await body.WriteAsync(buffer.AsMemory(0, read), context.RequestAborted);
        }
        return body.ToArray();
    }
}
