namespace Backend.Extensions.Startup;

/// <summary>
/// reads the authentication switches shared by startup and the startup warnings
/// </summary>
public static class AuthConfigurationExtensions {

    /// <summary>
    /// whether authentication is enabled (<c>Auth:Enabled</c>, default true)
    /// </summary>
    /// <param name="configuration">app configuration</param>
    /// <returns>true if authentication is enabled</returns>
    public static bool IsAuthEnabled(this IConfiguration configuration) => configuration.GetValue("Auth:Enabled", true);

    /// <summary>
    /// whether a JWT authority is configured (<c>Keycloak:Authority</c> is neither absent nor blank)
    /// </summary>
    /// <param name="configuration">app configuration</param>
    /// <returns>true if JWT bearer authentication can be registered</returns>
    public static bool IsJwtAuthorityConfigured(this IConfiguration configuration) => !string.IsNullOrWhiteSpace(configuration["Keycloak:Authority"]);
}
