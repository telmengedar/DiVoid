using Pooshit.Reflection;

namespace Backend.Models.Auth;

/// <summary>
/// a created enrollment waiting for its redemption
/// </summary>
[ReflectType]
public class EnrollmentDetails {

    /// <summary>
    /// id of the waiting api key row, deleting it withdraws the token
    /// </summary>
    public long ApiKeyId { get; set; }

    /// <summary>
    /// id of the enrolled user
    /// </summary>
    public long UserId { get; set; }

    /// <summary>
    /// name of the enrolled user
    /// </summary>
    public string Name { get; set; }

    /// <summary>
    /// permissions of the redeemed key
    /// </summary>
    public string[] Permissions { get; set; }

    /// <summary>
    /// time after which the token is refused
    /// </summary>
    public DateTime ExpiresAt { get; set; }

    /// <summary>
    /// one-time token, returned only here
    /// </summary>
    public string Token { get; set; }
}
