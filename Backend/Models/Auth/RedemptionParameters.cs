using Pooshit.Reflection;

namespace Backend.Models.Auth;

/// <summary>
/// parameters used to redeem an enrollment
/// </summary>
[ReflectType]
public class RedemptionParameters {

    /// <summary>
    /// one-time token of the enrollment
    /// </summary>
    public string Token { get; set; }

    /// <summary>
    /// full api key made by the redeeming machine
    /// </summary>
    public string Key { get; set; }
}
