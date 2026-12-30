using System;
using System.Security.Claims;
using System.Linq;
using System.Threading.Tasks;
using Backend.Errors.Exceptions;
using Backend.Models.Users;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Pooshit.AspNetCore.Services.Errors.Exceptions;
using Pooshit.Json;
using Pooshit.Ocelot.Entities;

namespace Backend.Auth;

/// <summary>
/// normalises a Keycloak-issued JWT principal into the same claim shape
/// that <see cref="ApiKeyAuthenticationHandler"/> produces, so that the
/// existing <see cref="PermissionAuthorizationHandler"/> works without changes.
///
/// Only principals authenticated via the JwtBearer scheme are touched;
/// API-key principals pass through unchanged.
/// </summary>
public class KeycloakClaimsTransformation : IClaimsTransformation {
    readonly IEntityManager database;
    readonly string userIdClaimName;
    readonly ILogger<KeycloakClaimsTransformation> logger;

    const string AugmentedIdentityType = "DiVoidAugmented";

    /// <summary>
    /// creates a new <see cref="KeycloakClaimsTransformation"/>
    /// </summary>
    /// <param name="database">access to database</param>
    /// <param name="configuration">application configuration</param>
    /// <param name="logger">logger</param>
    public KeycloakClaimsTransformation(
        IEntityManager database,
        IConfiguration configuration,
        ILogger<KeycloakClaimsTransformation> logger) {
        this.database = database;
        this.logger = logger;
        userIdClaimName = configuration["Keycloak:UserIdClaimName"] ?? "userId";
    }

    /// <inheritdoc />
    public async Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal) {
        if (principal.Identities.Any(identity => identity.AuthenticationType == AugmentedIdentityType))
            return principal;

        if (!principal.Identities.Any(identity => identity.AuthenticationType == DiVoidBearer.ValidatedJwtIdentityType))
            return principal;

        principal = WithoutDivoidClaims(principal);

        string userIdClaim = principal.FindFirstValue(userIdClaimName);
        if (string.IsNullOrEmpty(userIdClaim)) {
            logger.LogWarning("event=auth.jwt.no_user_id");
            return principal;
        }

        if (!long.TryParse(userIdClaim, out long userId)) {
            logger.LogWarning("event=auth.jwt.no_user_id");
            return principal;
        }

        User user;
        try {
            user = await database.Load<User>()
                                 .Where(u => u.Id == userId)
                                 .ExecuteEntityAsync();
        } catch (Exception ex) {
            logger.LogWarning(ex, "event=auth.jwt.lookup_failed userId={UserId}", userId);
            throw new AuthenticationUnavailableException("The user could not be checked, try again later");
        }

        if (user == null) {
            logger.LogWarning("event=auth.jwt.unknown_user userId={UserId}", userId);
            return principal;
        }

        if (!user.Enabled) {
            logger.LogWarning("event=auth.jwt.disabled_user userId={UserId}", userId);
            return principal;
        }

        // Build a new identity with DiVoid claims layered on top of the Keycloak ones.
        // We publish divoid.user_id (not NameIdentifier) so that the claim type is
        // unambiguous: NameIdentifier remains the underlying-scheme principal id (the
        // JWT sub), and divoid.user_id is always the DiVoid row id regardless of scheme.
        ClaimsIdentity identity = new(AugmentedIdentityType);
        identity.AddClaim(new Claim(ClaimsExtensions.DivoidUserIdClaimType, user.Id.ToString()));

        string[] permissions = string.IsNullOrEmpty(user.Permissions)
            ? []
            : Json.Read<string[]>(user.Permissions) ?? [];

        foreach (string permission in permissions)
            identity.AddClaim(new Claim("permission", permission));

        logger.LogInformation("event=auth.jwt.success userId={UserId}", userId);

        ClaimsPrincipal augmented = new(principal);
        augmented.AddIdentity(identity);
        return augmented;
    }

    static ClaimsPrincipal WithoutDivoidClaims(ClaimsPrincipal principal) =>
        new(principal.Identities.Select(identity => {
            ClaimsIdentity copy = identity.Clone();
            foreach (Claim claim in copy.Claims.Where(IsDivoidClaim).ToArray())
                copy.RemoveClaim(claim);
            return copy;
        }).ToArray());

    static bool IsDivoidClaim(Claim claim) =>
        claim.Type.StartsWith("divoid.", StringComparison.OrdinalIgnoreCase) ||
        claim.Type.Equals("permission", StringComparison.OrdinalIgnoreCase);
}
