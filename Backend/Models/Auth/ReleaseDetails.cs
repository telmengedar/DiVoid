using Pooshit.Reflection;

namespace Backend.Models.Auth;

/// <summary>
/// a release which allows one exchange of one key
/// </summary>
[ReflectType]
public class ReleaseDetails {

    /// <summary>
    /// the signed release, useless without the key it names
    /// </summary>
    public string Release { get; set; }

    /// <summary>
    /// time after which the release is refused
    /// </summary>
    public DateTime ExpiresAt { get; set; }

    /// <summary>
    /// public key id of the released key
    /// </summary>
    public string KeyId { get; set; }

    /// <summary>
    /// id of the user of the released key
    /// </summary>
    public long UserId { get; set; }

    /// <summary>
    /// name of the user of the released key
    /// </summary>
    public string Name { get; set; }

    /// <summary>
    /// permissions of the released key
    /// </summary>
    public string[] Permissions { get; set; }
}
