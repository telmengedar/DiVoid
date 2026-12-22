using System.Security.Claims;
using Backend.Auth;
using Backend.Models.Teams;
using Pooshit.Json;

namespace Backend.Services.Teams;

/// <summary>The administrator-pinned first approval adapter identities.</summary>
public sealed class TeamsApprovalOptions {
    /// <summary>Loads optional purpose and native subject bindings.</summary>
    /// <param name="configuration">The protected deployment configuration.</param>
    /// <param name="teams">The ordinary native transport identity.</param>
    public TeamsApprovalOptions(IConfiguration configuration, TeamsRoutingOptions teams) {
        IConfigurationSection section = configuration.GetSection("Teams:Approval");
        Enabled = section.GetValue<bool>("Enabled");
        if (!Enabled)
            return;
        if (!configuration.GetValue("Auth:Enabled", true))
            throw new InvalidOperationException("Teams approval requires enabled API-key authentication.");
        string[] fields = ["RealmId", "IssuerBindingId", "IssuerBindingRevision", "ApproverBindingId",
            "ApproverBindingRevision", "TenantId", "BotId", "FromId", "AadObjectId", "ConversationId"];
        Dictionary<string, object> values = new();
        foreach (string field in fields) {
            string value = section[field];
            if (string.IsNullOrWhiteSpace(value))
                throw new InvalidOperationException("Teams approval requires complete bounded identity bindings.");
            if ((field is "RealmId" or "IssuerBindingId" or "IssuerBindingRevision" or "ApproverBindingId" or "ApproverBindingRevision") &&
                new System.Text.UTF8Encoding(false, true).GetByteCount(value) > 128)
                throw new InvalidOperationException("Teams approval requires bounded protocol bindings.");
            values[field] = value;
        }
        foreach (string field in new[] { "RegistrarUserId", "RegistrarApiKeyId", "VerifierUserId", "VerifierApiKeyId", "HandlerUserId", "HandlerApiKeyId" }) {
            long value = section.GetValue<long>(field);
            if (value <= 0)
                throw new InvalidOperationException("Teams approval requires positive purpose principal bindings.");
            values[field] = value;
        }
        if (!teams.Enabled || !Guid.TryParse((string)values["TenantId"], out Guid tenant) ||
            tenant == Guid.Empty || (teams.AllowedTenantIds.Count > 0 && !teams.AllowedTenantIds.Contains(tenant)) ||
            new[] { values["RegistrarUserId"], values["VerifierUserId"], values["HandlerUserId"] }.Distinct().Count() != 3 ||
            new[] { values["RegistrarApiKeyId"], values["VerifierApiKeyId"], values["HandlerApiKeyId"] }.Distinct().Count() != 3)
            throw new InvalidOperationException("Teams approval requires separate qualified purpose identities and tenant.");
        values["TenantId"] = tenant.ToString("D");
        values["BotAppId"] = teams.BotAppId;
        values["CredentialTenant"] = teams.CredentialTenant;
        Binding = Json.Read<TeamsApprovalBinding>(Json.WriteString(values));
    }

    /// <summary>Whether the optional first approval adapter is configured.</summary>
    public bool Enabled { get; }

    internal TeamsApprovalBinding Binding { get; }

    internal bool Permits(ClaimsPrincipal caller, string purpose) {
        if (!Enabled || !caller.Identities.Any(identity => identity.IsAuthenticated && identity.AuthenticationType == ApiKeyAuthenticationHandler.SchemeName) ||
            !long.TryParse(caller.FindFirstValue("divoid.api_key_id"), out long key))
            return false;
        long user = caller.GetDivoidUserId();
        return purpose switch {
            "registrar" => user == Binding.RegistrarUserId && key == Binding.RegistrarApiKeyId && caller.HasClaim("permission", "write"),
            "verifier" => user == Binding.VerifierUserId && key == Binding.VerifierApiKeyId && caller.HasClaim("permission", "read"),
            "handler" => user == Binding.HandlerUserId && key == Binding.HandlerApiKeyId && caller.HasClaim("permission", "write"),
            _ => false
        };
    }
}
