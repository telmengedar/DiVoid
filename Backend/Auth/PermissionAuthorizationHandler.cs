using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;

namespace Backend.Auth;

/// <summary>
/// authorization handler that resolves the permission implication chain:
/// admin ⇒ write ⇒ read and admin ⇒ enroll, while message stands in for read and write on the message key routes only
/// </summary>
public class PermissionAuthorizationHandler : AuthorizationHandler<PermissionRequirement> {
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, PermissionRequirement requirement) {
        if (SatisfiesPermission(context, requirement.Permission))
            context.Succeed(requirement);
        return Task.CompletedTask;
    }

    static bool SatisfiesPermission(AuthorizationHandlerContext context, string required) {
        // admin implies write implies read
        return required switch {
            "read"  => HasPermission(context, "read")  || HasPermission(context, "write") || HasPermission(context, "admin") || IsMessageKeyRoute(context),
            "write" => HasPermission(context, "write") || HasPermission(context, "admin") || IsMessageKeyRoute(context),
            "admin" => HasPermission(context, "admin"),
            "enroll" => HasPermission(context, "enroll") || HasPermission(context, "admin"),
            _       => HasPermission(context, required)
        };
    }

    static bool IsMessageKeyRoute(AuthorizationHandlerContext context)
        => HasPermission(context, "message")
           && context.Resource is HttpContext request
           && request.GetEndpoint()?.Metadata.GetMetadata<MessageKeyRouteAttribute>() != null;

    static bool HasPermission(AuthorizationHandlerContext context, string permission)
        => context.User.HasClaim("permission", permission);
}
