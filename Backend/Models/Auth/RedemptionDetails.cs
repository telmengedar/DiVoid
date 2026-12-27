using Pooshit.Reflection;

namespace Backend.Models.Auth;

/// <summary>
/// nonsecret result of a redeemed enrollment or an exchanged key
/// </summary>
[ReflectType]
public class RedemptionDetails {

    /// <summary>
    /// id of the user of the new key
    /// </summary>
    public long UserId { get; set; }

    /// <summary>
    /// name of the user of the new key
    /// </summary>
    public string Name { get; set; }

    /// <summary>
    /// permissions of the new key
    /// </summary>
    public string[] Permissions { get; set; }
}
