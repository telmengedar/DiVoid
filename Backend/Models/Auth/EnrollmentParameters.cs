using Pooshit.Reflection;

namespace Backend.Models.Auth;

/// <summary>
/// parameters used to create an enrollment, naming either a new user or an existing one
/// </summary>
[ReflectType]
public class EnrollmentParameters {

    /// <summary>
    /// name of the user to create
    /// </summary>
    public string Name { get; set; }

    /// <summary>
    /// id of the existing user whose keys the redemption replaces
    /// </summary>
    public long? UserId { get; set; }

    /// <summary>
    /// permissions of the redeemed key, read and write if not specified
    /// </summary>
    public string[] Permissions { get; set; }
}
