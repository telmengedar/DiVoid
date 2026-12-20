namespace Backend.Auth;

/// <summary>
/// name of the authentication scheme which accepts DiVoid JWTs and API keys
/// </summary>
public static class DiVoidBearer {

    /// <summary>
    /// name of the combined bearer scheme
    /// </summary>
    public const string SchemeName = "DiVoidBearer";

    /// <summary>
    /// authentication type of the identity which marks a principal the DiVoid JWT scheme validated
    /// </summary>
    public const string ValidatedJwtIdentityType = "DiVoidValidatedJwt";
}
