using Pooshit.Reflection;

namespace Backend.Models.Auth;

/// <summary>
/// parameters used to exchange the key of the caller
/// </summary>
[ReflectType]
public class ExchangeParameters {

    /// <summary>
    /// full api key made by the calling machine
    /// </summary>
    public string Key { get; set; }

    /// <summary>
    /// release for the calling key
    /// </summary>
    public string Release { get; set; }
}
