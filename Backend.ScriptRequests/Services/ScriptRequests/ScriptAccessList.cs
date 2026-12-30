using System.Reflection;
using Backend.Models.ScriptRequests;

namespace Backend.Services.ScriptRequests;

/// <summary>The configured accesses which are offered.</summary>
public sealed class ScriptAccessList {
    readonly ScriptRequestOptions options;
    readonly HashSet<string> offered = new(StringComparer.Ordinal);

    /// <summary>Takes the accesses of the configuration and logs why one is left out.</summary>
    /// <param name="options">The configuration.</param>
    /// <param name="written">The section the accesses were read from.</param>
    /// <param name="catalog">The known scripts, whose names no access may take.</param>
    /// <param name="logger">The log.</param>
    public ScriptAccessList(ScriptRequestOptions options, IConfiguration written, ScriptCatalog catalog, ILogger<ScriptAccessList> logger) {
        this.options = options;
        foreach ((string name, ScriptAccess access) in options.Access) {
            string reason = Reads(written.GetSection(name), typeof(ScriptAccess))
                ? Refusal(name, access, catalog)
                : "configuration_not_understood";
            if (reason == null)
                offered.Add(name);
            else
                logger.LogError("event=script-access.refused access={Access} reason={Reason}", name, reason);
        }
    }

    /// <summary>Finds an offered access.</summary>
    /// <param name="name">The name.</param>
    /// <returns>The access as configured now, null when none is offered.</returns>
    public ScriptAccess Find(string name) => name != null && offered.Contains(name) ? options.Access[name] : null;

    /// <summary>What a request freezes of an access.</summary>
    /// <param name="name">The name.</param>
    /// <param name="access">The access.</param>
    /// <returns>The access without its secrets.</returns>
    public static ScriptTarget Target(string name, ScriptAccess access) => new() {
        Name = name, Description = access.Description, Address = access.Address, User = access.User, Paths = access.Paths
    };

    static bool Reads(IConfigurationSection section, Type type) => section.GetChildren().All(child => {
        Type value = type.GetProperty(child.Key, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase)?.PropertyType;
        if (value == null)
            return false;
        if (!value.IsArray)
            return !child.GetChildren().Any();

        Type entry = value.GetElementType();
        return child.GetChildren().Any() && child.GetChildren()
            .All(item => entry == typeof(string) ? item.Value != null : item.Value == null && Reads(item, entry));
    });

    static bool IsComplete(ScriptAccessPath line) =>
        line.ValueField == null == (line.Values == null) &&
        line.NegativeField == null == (line.NegativeRequiresTrue == null) &&
        (!line.RequireOldValue || line.PatchPaths != null);

    static string Refusal(string name, ScriptAccess access, ScriptCatalog catalog) {
        if (catalog.Knows(name))
            return "name_of_a_known_script";
        if (access.Kind != "http")
            return "unknown_kind";
        if (!Uri.TryCreate(access.Address, UriKind.Absolute, out Uri address) || address.Scheme != Uri.UriSchemeHttps ||
            address.PathAndQuery != "/" || address.UserInfo != "" || address.Fragment != "")
            return "address_is_no_https_origin";
        if (!Uri.TryCreate(access.TokenAddress, UriKind.Absolute, out Uri token) || token.Scheme != Uri.UriSchemeHttps)
            return "token_address_is_not_https";
        if (string.IsNullOrEmpty(access.ClientId) || string.IsNullOrEmpty(access.ClientSecret))
            return "client_missing";
        return access.Paths.All(IsComplete) ? null : "limit_incomplete";
    }
}
