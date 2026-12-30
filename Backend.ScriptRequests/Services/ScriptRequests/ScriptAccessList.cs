using Backend.Models.ScriptRequests;

namespace Backend.Services.ScriptRequests;

/// <summary>The configured accesses which are offered.</summary>
public sealed class ScriptAccessList {
    readonly ScriptRequestOptions options;
    readonly HashSet<string> offered = new(StringComparer.Ordinal);

    /// <summary>Takes the accesses of the configuration and logs why one is left out.</summary>
    /// <param name="options">The configuration.</param>
    /// <param name="catalog">The known scripts, whose names no access may take.</param>
    /// <param name="logger">The log.</param>
    public ScriptAccessList(ScriptRequestOptions options, ScriptCatalog catalog, ILogger<ScriptAccessList> logger) {
        this.options = options;
        foreach ((string name, ScriptAccess access) in options.Access) {
            string reason = Refusal(name, access, catalog);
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
        return string.IsNullOrEmpty(access.ClientId) || string.IsNullOrEmpty(access.ClientSecret) ? "client_missing" : null;
    }
}
