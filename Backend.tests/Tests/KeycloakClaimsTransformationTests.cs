#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Backend.Auth;
using Backend.Models.Users;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using Pooshit.Ocelot.Entities;
using Backend.tests.Fixtures;

namespace Backend.tests.Tests;

/// <summary>
/// Unit tests for KeycloakClaimsTransformation claim-emission shape (DiVoid #240).
/// After the refactor, the transformation emits divoid.user_id instead of a second NameIdentifier.
/// Substitution probe: remove the divoid.user_id AddClaim call in KeycloakClaimsTransformation
/// and the count-is-1 tests fail, confirming they are load-bearing per #275.
/// </summary>
[TestFixture, Parallelizable]
public class KeycloakClaimsTransformationTests {
    const string Authority = "https://test-keycloak.local/realms/master";

    static IConfiguration BuildConfig(string userIdClaimName = "userId") =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> {
                ["Keycloak:UserIdClaimName"] = userIdClaimName
            })
            .Build();

    static ClaimsPrincipal BuildJwtPrincipal(string sub, long? divoidUserId = null, string issuer = Authority, bool validated = true) {
        ClaimsIdentity identity = new("Bearer");
        identity.AddClaim(new Claim("iss", issuer));
        identity.AddClaim(new Claim(ClaimTypes.NameIdentifier, sub));
        if (divoidUserId.HasValue)
            identity.AddClaim(new Claim("userId", divoidUserId.Value.ToString()));
        ClaimsPrincipal principal = new(identity);
        if (validated)
            principal.AddIdentity(new ClaimsIdentity(DiVoidBearer.ValidatedJwtIdentityType));
        return principal;
    }

    static async Task<long> InsertEnabledUserAsync(IEntityManager db, string name) {
        return await db.Insert<User>()
                       .Columns(u => u.Name, u => u.Email, u => u.Enabled, u => u.Permissions, u => u.CreatedAt)
                       .Values(name, name + "@test.com", true, null, DateTime.UtcNow)
                       .ReturnID()
                       .ExecuteAsync();
    }


    [Test, Parallelizable]
    public async Task TransformAsync_EnabledUser_EmitsExactlyOneDivoidUserIdClaim() {
        using DatabaseFixture db = new();
        long userId = await InsertEnabledUserAsync(db.EntityManager, "transform-emit");
        KeycloakClaimsTransformation t = new(db.EntityManager, BuildConfig(), NullLogger<KeycloakClaimsTransformation>.Instance);
        ClaimsPrincipal principal = BuildJwtPrincipal(sub: "some-sub", divoidUserId: userId);
        ClaimsPrincipal augmented = await t.TransformAsync(principal);
        IEnumerable<Claim> claims = augmented.FindAll(ClaimsExtensions.DivoidUserIdClaimType);
        Assert.That(claims, Has.Exactly(1).Items,
            "Transformation must emit exactly one divoid.user_id claim");
        Assert.That(claims.First().Value, Is.EqualTo(userId.ToString()),
            "divoid.user_id must carry the DiVoid row id");
    }


    [TestCase(true), Parallelizable, Category("Unit")]
    [TestCase(false)]
    [Description("DiVoid #44213: identity and permissions come from the database only, whatever the token carries and whether or not the user is known.")]
    public async Task TransformAsync_TokenCarriesDivoidClaims_DropsThem(bool known) {
        using DatabaseFixture db = new();
        long userId = known ? await InsertEnabledUserAsync(db.EntityManager, "transform-forged") : 4711;
        KeycloakClaimsTransformation t = new(db.EntityManager, BuildConfig(), NullLogger<KeycloakClaimsTransformation>.Instance);
        ClaimsPrincipal principal = BuildJwtPrincipal(sub: "some-sub", divoidUserId: userId);
        ClaimsIdentity token = principal.Identities.First();
        token.AddClaim(new Claim("divoid.augmented", "1"));
        token.AddClaim(new Claim("divoid.user_id", "1234"));
        token.AddClaim(new Claim("DiVoid.User_Id", "1234"));
        token.AddClaim(new Claim("Permission", "admin"));

        ClaimsPrincipal augmented = await t.TransformAsync(principal);

        Assert.That(augmented.FindAll(ClaimsExtensions.DivoidUserIdClaimType).Select(c => c.Value),
            Is.EqualTo(known ? new[] { userId.ToString() } : Array.Empty<string>()));
        Assert.That(augmented.HasClaim(c => c.Type.Equals("permission", StringComparison.OrdinalIgnoreCase)), Is.False);
    }


    [Test, Parallelizable]
    public async Task TransformAsync_EnabledUser_DoesNotAddExtraNameIdentifierClaim() {
        using DatabaseFixture db = new();
        long userId = await InsertEnabledUserAsync(db.EntityManager, "transform-no-ni");
        KeycloakClaimsTransformation t = new(db.EntityManager, BuildConfig(), NullLogger<KeycloakClaimsTransformation>.Instance);
        string originalSub = "original-sub-uuid";
        ClaimsPrincipal principal = BuildJwtPrincipal(sub: originalSub, divoidUserId: userId);
        ClaimsPrincipal augmented = await t.TransformAsync(principal);
        IEnumerable<Claim> nameIdClaims = augmented.FindAll(ClaimTypes.NameIdentifier);
        Assert.That(nameIdClaims, Has.Exactly(1).Items,
            "Transformation must not add a second NameIdentifier");
        Assert.That(nameIdClaims.First().Value, Is.EqualTo(originalSub),
            "The sole NameIdentifier must be the original Keycloak sub");
    }


    [Test, Parallelizable]
    public async Task TransformAsync_NumericSub_DivoidUserIdClaimCarriesCorrectId() {
        using DatabaseFixture db = new();
        long userId = await InsertEnabledUserAsync(db.EntityManager, "transform-numeric-sub");
        KeycloakClaimsTransformation t = new(db.EntityManager, BuildConfig(), NullLogger<KeycloakClaimsTransformation>.Instance);
        ClaimsPrincipal principal = BuildJwtPrincipal(sub: "42", divoidUserId: userId);
        ClaimsPrincipal augmented = await t.TransformAsync(principal);
        IEnumerable<Claim> claims = augmented.FindAll(ClaimsExtensions.DivoidUserIdClaimType);
        Assert.That(claims, Has.Exactly(1).Items,
            "divoid.user_id must be present even when sub is numeric");
        Assert.That(claims.First().Value, Is.EqualTo(userId.ToString()),
            "divoid.user_id must carry the row id, not the numeric sub");
    }


    [Test, Parallelizable]
    public async Task TransformAsync_CalledTwice_DoesNotDuplicateDivoidUserIdClaim() {
        using DatabaseFixture db = new();
        long userId = await InsertEnabledUserAsync(db.EntityManager, "transform-idempotent");
        KeycloakClaimsTransformation t = new(db.EntityManager, BuildConfig(), NullLogger<KeycloakClaimsTransformation>.Instance);
        ClaimsPrincipal principal = BuildJwtPrincipal(sub: "some-sub", divoidUserId: userId);
        ClaimsPrincipal first  = await t.TransformAsync(principal);
        ClaimsPrincipal second = await t.TransformAsync(first);
        IEnumerable<Claim> claims = second.FindAll(ClaimsExtensions.DivoidUserIdClaimType);
        Assert.That(claims, Has.Exactly(1).Items,
            "Calling transformation twice must not duplicate divoid.user_id");
        Assert.That(second, Is.SameAs(first));
    }


    [Test, Parallelizable]
    public async Task TransformAsync_PrincipalOfForeignScheme_ReturnsPrincipalUnaugmented() {
        using DatabaseFixture db = new();
        long userId = await InsertEnabledUserAsync(db.EntityManager, "transform-foreign-scheme");
        KeycloakClaimsTransformation t = new(db.EntityManager, BuildConfig(), NullLogger<KeycloakClaimsTransformation>.Instance);
        ClaimsPrincipal foreign = BuildJwtPrincipal(sub: "bot", divoidUserId: userId, validated: false);
        ClaimsPrincipal own = BuildJwtPrincipal(sub: "own", divoidUserId: userId);

        ClaimsPrincipal foreignResult = await t.TransformAsync(foreign);
        ClaimsPrincipal ownResult = await t.TransformAsync(own);

        Assert.That(ownResult.FindAll(ClaimsExtensions.DivoidUserIdClaimType), Has.Exactly(1).Items,
            "A principal the DiVoid JWT scheme validated must be augmented, otherwise the foreign result proves nothing");
        Assert.That(foreignResult.Identities.Count(), Is.EqualTo(1));
        Assert.That(foreignResult.HasClaim(claim => claim.Type == ClaimsExtensions.DivoidUserIdClaimType), Is.False,
            "A principal of a foreign scheme must come back unaugmented even if it carries the configured issuer and a user id");
    }


    [Test, Parallelizable]
    public async Task TransformAsync_ValidatedPrincipalWithOtherIssuer_Augments() {
        using DatabaseFixture db = new();
        long userId = await InsertEnabledUserAsync(db.EntityManager, "transform-discovery-issuer");
        KeycloakClaimsTransformation t = new(db.EntityManager, BuildConfig(), NullLogger<KeycloakClaimsTransformation>.Instance);

        ClaimsPrincipal result = await t.TransformAsync(BuildJwtPrincipal(sub: "own", divoidUserId: userId, issuer: Authority + "/"));

        Assert.That(result.FindAll(ClaimsExtensions.DivoidUserIdClaimType), Has.Exactly(1).Items);
    }


    [Test, Parallelizable]
    public async Task TransformAsync_ApiKeyPrincipal_PassesThroughUnchanged() {
        using DatabaseFixture db = new();
        LogCapture capture = new();
        KeycloakClaimsTransformation t = new(db.EntityManager, BuildConfig(), LoggerFactory.Create(builder => builder.AddProvider(capture)).CreateLogger<KeycloakClaimsTransformation>());
        ClaimsIdentity identity = new("ApiKey");
        identity.AddClaim(new Claim("divoid.user_id", "10"));
        ClaimsPrincipal principal = new(identity);
        ClaimsPrincipal result = await t.TransformAsync(principal);
        Assert.That(result.Identities.Count(), Is.EqualTo(1),
            "API-key principal (not validated by the JWT scheme) must pass through without additional identities");
        Assert.That(capture.Messages, Is.Empty,
            "An API-key principal carries no user id claim, so any JWT augmentation attempt would log auth.jwt.no_user_id");
    }


    [Test, Parallelizable]
    public async Task TransformAsync_DisabledUser_DoesNotEmitDivoidUserIdClaim() {
        using DatabaseFixture db = new();
        long userId = await db.EntityManager.Insert<User>()
                              .Columns(u => u.Name, u => u.Email, u => u.Enabled, u => u.Permissions, u => u.CreatedAt)
                              .Values("transform-disabled", "disabled@test.com", false, null, DateTime.UtcNow)
                              .ReturnID()
                              .ExecuteAsync();
        KeycloakClaimsTransformation t = new(db.EntityManager, BuildConfig(), NullLogger<KeycloakClaimsTransformation>.Instance);
        ClaimsPrincipal principal = BuildJwtPrincipal(sub: "some-sub", divoidUserId: userId);
        ClaimsPrincipal result = await t.TransformAsync(principal);
        IEnumerable<Claim> claims = result.FindAll(ClaimsExtensions.DivoidUserIdClaimType);
        Assert.That(claims, Is.Empty,
            "Disabled user: augmentation skipped, no divoid.user_id emitted");
    }
}
