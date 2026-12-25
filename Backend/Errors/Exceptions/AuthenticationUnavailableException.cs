namespace Backend.Errors.Exceptions;

/// <summary>
/// thrown by auth handlers when a credential could not be checked (HTTP 503)
/// </summary>
public class AuthenticationUnavailableException : Exception {
    /// <summary>
    /// creates a new <see cref="AuthenticationUnavailableException"/>
    /// </summary>
    /// <param name="detail">human-readable reason string (becomes the <c>text</c> field)</param>
    public AuthenticationUnavailableException(string detail) : base(detail) { }
}
