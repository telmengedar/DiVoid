using System.Net;
using System.Text;
using Backend.Auth;
using Backend.Services.Teams;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Routing;
using Pooshit.Json;

namespace Backend.Extensions.Startup;

/// <summary>Maps the purpose-pinned private first Teams approval adapter.</summary>
public static class TeamsApprovalExtensions {
    /// <summary>Registers private approval resources with authorization before application body access.</summary>
    /// <param name="endpoints">The application route builder.</param>
    /// <returns>The application route builder.</returns>
    public static IEndpointRouteBuilder MapTeamsApprovals(this IEndpointRouteBuilder endpoints) {
        const string root = "/i1/teams/approval-requests";
        endpoints.MapPost(root, (Func<HttpContext, Task<IResult>>)(context => Process(context, "register")));
        endpoints.MapGet(root + "/{approvalId}", (Func<HttpContext, Task<IResult>>)(context => Process(context, "read")));
        endpoints.MapPut(root + "/{approvalId}/messages/card", (Func<HttpContext, Task<IResult>>)(context => Process(context, "dispatch")));
        endpoints.MapGet(root + "/{approvalId}/messages/card", (Func<HttpContext, Task<IResult>>)(context => Process(context, "status")));
        endpoints.MapGet(root + "/{approvalId}/decisions/{decisionRef}", (Func<HttpContext, Task<IResult>>)(context => Process(context, "proof")));
        return endpoints;
    }

    static async Task<IResult> Process(HttpContext context, string operation) {
        TeamsApprovalOptions options = context.RequestServices.GetRequiredService<TeamsApprovalOptions>();
        if (!options.Enabled)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        AuthenticateResult authentication = await context.AuthenticateAsync(ApiKeyAuthenticationHandler.SchemeName);
        if (!authentication.Succeeded)
            return Results.StatusCode(StatusCodes.Status401Unauthorized);
        string[] purposes = operation switch {
            "register" => ["registrar"], "read" => ["registrar", "verifier"], "proof" => ["verifier"], _ => ["handler"]
        };
        if (!purposes.Any(purpose => options.Permits(authentication.Principal, purpose)))
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        string id = context.Request.RouteValues["approvalId"] as string;
        if (operation != "register" && (!Guid.TryParseExact(id, "D", out Guid parsed) || parsed.ToString("D") != id))
            throw TeamsApprovalCodec.Error(HttpStatusCode.NotFound, "approval_not_found");
        ITeamsApprovalService approvals = context.RequestServices.GetRequiredService<ITeamsApprovalService>();
        object result;
        if (operation == "register")
            result = await approvals.RegisterApproval(await ReadBody(context, 24 * 1024), context.RequestAborted);
        else if (operation == "dispatch") {
            if ((await ReadBody(context, 24 * 1024)).Length != 0)
                throw TeamsApprovalCodec.Error(HttpStatusCode.BadRequest, "invalid-body");
            result = await approvals.DispatchApproval(id, context.RequestAborted);
        } else if (operation == "status")
            result = await approvals.ApprovalStatus(id);
        else if (operation == "proof")
            result = await approvals.ApprovalProof(id, context.Request.RouteValues["decisionRef"] as string);
        else
            result = await approvals.GetApproval(id);
        return Results.Text(Json.WriteString(result), "application/json", Encoding.UTF8);
    }

    static async Task<string> ReadBody(HttpContext context, int maximum) {
        if (context.Request.ContentLength > maximum)
            throw TeamsApprovalCodec.Error(HttpStatusCode.RequestEntityTooLarge, "approval_body_too_large");
        using MemoryStream body = new();
        byte[] buffer = new byte[4096];
        int read;
        while ((read = await context.Request.Body.ReadAsync(buffer, context.RequestAborted)) != 0) {
            if (body.Length + read > maximum)
                throw TeamsApprovalCodec.Error(HttpStatusCode.RequestEntityTooLarge, "approval_body_too_large");
            body.Write(buffer, 0, read);
        }
        try {
            return new UTF8Encoding(false, true).GetString(body.ToArray());
        } catch (DecoderFallbackException) {
            throw TeamsApprovalCodec.Error(HttpStatusCode.BadRequest, "invalid-body");
        }
    }
}
