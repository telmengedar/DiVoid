using Pooshit.Reflection;

namespace Backend.Models.Auth;

/// <summary>
/// nonsecret result of a redeemed enrollment
/// </summary>
[ReflectType]
public class RedemptionDetails {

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
}
