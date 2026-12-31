using System.Reflection;
using Backend.Models.ScriptRequests;

namespace Backend.Services.ScriptRequests;

/// <summary>The configured accesses which are offered.</summary>
public sealed class ScriptAccessList {
    readonly ScriptRequestOptions options;
    readonly HashSet<string> offered = new(StringComparer.Ordinal);

    /// <summary>Takes the accesses of the configuration and logs why one is left out.</summary>
    /// <param name="options">The configuration.</param>
    /// <param name="configuration">The configuration, for how the accesses are written and which database is DiVoid's own.</param>
    /// <param name="catalog">The known scripts, whose names no access may take.</param>
    /// <param name="logger">The log.</param>
    public ScriptAccessList(ScriptRequestOptions options, IConfiguration configuration, ScriptCatalog catalog, ILogger<ScriptAccessList> logger) {
        this.options = options;
        IConfigurationSection written = configuration.GetSection("Scripts:Access");
        foreach ((string name, ScriptAccess access) in options.Access) {
            string reason = Reads(written.GetSection(name), typeof(ScriptAccess))
                ? Refusal(name, access, catalog, configuration)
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
        Name = name, Description = access.Description, Address = access.Address, User = access.User, Paths = access.Paths,
        Host = access.Host, Port = access.Port == 0 ? null : access.Port, Database = access.Database, Rights = access.Rights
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
        line.NegativeField == null == (line.NegativeRequiresTrue == null);

    static string Refusal(string name, ScriptAccess access, ScriptCatalog catalog, IConfiguration configuration) {
        if (catalog.Knows(name))
            return "name_of_a_known_script";
        return access.Kind switch {
            "http" => ApiRefusal(access),
            "postgres" => DatabaseRefusal(access, configuration),
            _ => "unknown_kind"
        };
    }

    static string DatabaseRefusal(ScriptAccess access, IConfiguration configuration) {
        if (new[] { access.Description, access.Host, access.Database, access.User, access.Password }.Any(string.IsNullOrEmpty) ||
            access.Port <= 0)
            return "target_incomplete";
        if (Uri.CheckHostName(access.Host) == UriHostNameType.Unknown)
            return "host_is_no_host_name";
        if (IsOwnDatabase(access, configuration))
            return "own_database";
        return access.Rights switch {
            "read" => null,
            "change" => "changing_is_not_built",
            _ => "rights_missing"
        };
    }

    static bool IsOwnDatabase(ScriptAccess access, IConfiguration configuration) =>
        configuration["Database:Type"] != "Sqlite" &&
        string.Equals(access.Host.TrimEnd('.'), configuration["Database:Host"]?.TrimEnd('.'), StringComparison.OrdinalIgnoreCase) &&
        access.Port == configuration.GetValue("Database:Port", 5432) &&
        string.Equals(access.Database, configuration["Database:Instance"], StringComparison.OrdinalIgnoreCase);

    static string ApiRefusal(ScriptAccess access) {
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
