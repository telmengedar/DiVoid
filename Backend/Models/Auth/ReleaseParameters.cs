using Pooshit.Reflection;

namespace Backend.Models.Auth;

/// <summary>
/// parameters used to release the exchange of a key
/// </summary>
[ReflectType]
public class ReleaseParameters {

    /// <summary>
    /// public key id of the key to be exchanged, the part before the dot
    /// </summary>
    public string KeyId { get; set; }
}
