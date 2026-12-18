using System.Text;
using System.Text.Json;

namespace Backend.Services.Teams;

/// <summary>Describes bounded unvalidated payload contents without returning claim values.</summary>
internal static class TeamsFileTokenComparison {
    const string SharePoint = "00000003-0000-0ff1-ce00-000000000000";

    internal static TeamsFileTokenProfile Read(string token, string host, string tenant, string bot) {
        if (string.IsNullOrEmpty(token)) return new("absent");
        if (token.Length > 65536) return new();
        string[] segments = token.Split('.');
        if (segments.Length != 3 || segments.Any(segment => segment.Length == 0)) return new();
        string payload = segments[1];
        if (payload.Length > 43691 || payload.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not '-' and not '_')) return new();
        try {
            byte[] bytes = Convert.FromBase64String(payload.Replace('-', '+').Replace('_', '/') + new string('=', (4 - payload.Length % 4) % 4));
            if (bytes.Length > 32768) return new();
            using JsonDocument document = JsonDocument.Parse(new UTF8Encoding(false, true).GetString(bytes), new JsonDocumentOptions { MaxDepth = 8 });
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return new();
            HashSet<string> names = new(StringComparer.Ordinal);
            foreach (JsonProperty property in root.EnumerateObject())
                if (!names.Add(property.Name)) return new();
            string audience = Text(root, "aud");
            (string kind, bool? resource, bool? audienceHost) = Audience(audience, host);
            Guid? tokenTenant = Id(root, "tid");
            Guid? app = Id(root, "appid"), party = Id(root, "azp");
            bool hasApp = root.TryGetProperty("appid", out _), hasParty = root.TryGetProperty("azp", out _);
            Guid? client = hasApp && hasParty ? app.HasValue && app == party ? app : null : hasApp ? app : party;
            bool? roles = false;
            if (root.TryGetProperty("roles", out JsonElement roleValues)) {
                roles = roleValues.ValueKind == JsonValueKind.Array ? roleValues.GetArrayLength() > 0 : null;
                if (roleValues.ValueKind == JsonValueKind.Array && roleValues.EnumerateArray().Any(role => role.ValueKind != JsonValueKind.String || string.IsNullOrEmpty(role.GetString()))) roles = null;
            }
            return new("readable", kind, resource, audienceHost,
                tokenTenant.HasValue && Guid.TryParseExact(tenant, "D", out Guid selected) && selected != Guid.Empty ? tokenTenant == selected : null,
                client.HasValue && Guid.TryParseExact(bot, "D", out Guid expected) && expected != Guid.Empty ? client == expected : null, roles);
        } catch (Exception error) when (error is FormatException or DecoderFallbackException or JsonException or ArgumentException or InvalidOperationException) {
            return new();
        }
    }

    static string Text(JsonElement root, string name) => root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    static Guid? Id(JsonElement root, string name) {
        string value = Text(root, name);
        return value?.Length == 36 && Guid.TryParseExact(value, "D", out Guid id) && id != Guid.Empty ? id : null;
    }

    static (string Kind, bool? Resource, bool? Host) Audience(string value, string host) {
        if (string.IsNullOrEmpty(value)) return ("unknown", null, null);
        string family = value.StartsWith("api://", StringComparison.OrdinalIgnoreCase) ? value[6..] : value;
        if (family.Equals(SharePoint, StringComparison.OrdinalIgnoreCase)) return ("sharepoint-app-id", true, null);
        if (family.StartsWith(SharePoint + "/", StringComparison.OrdinalIgnoreCase)) {
            string suffix = family[(SharePoint.Length + 1)..];
            if (Uri.CheckHostName(suffix) == UriHostNameType.Dns && Uri.TryCreate("https://" + suffix, UriKind.Absolute, out Uri qualified) && TeamsAttachmentNetwork.IsHttpsDns(qualified))
                return ("sharepoint-app-id-host", true, qualified.IdnHost.Equals(host, StringComparison.OrdinalIgnoreCase));
        }
        if (Uri.TryCreate(value, UriKind.Absolute, out Uri uri) && TeamsAttachmentNetwork.IsHttpsDns(uri) && uri.AbsolutePath == "/" && string.IsNullOrEmpty(uri.Query))
            return ("https-url", TeamsAttachmentNetwork.UnderHost(uri.IdnHost, "sharepoint.com"), uri.IdnHost.Equals(host, StringComparison.OrdinalIgnoreCase));
        return ("other", false, null);
    }
}
