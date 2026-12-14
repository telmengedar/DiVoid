namespace Backend.Models.Auth;

/// <summary>
/// nonsecret result of ensuring a user and its api key
/// </summary>
public class EnsureKeyReceipt {

    /// <summary>
    /// created or verified
    /// </summary>
    public string Outcome { get; set; }

    /// <summary>
    /// id of the user owning the key
    /// </summary>
    public long UserId { get; set; }

    /// <summary>
    /// id of the key row
    /// </summary>
    public long ApiKeyId { get; set; }

    /// <summary>
    /// public identifier of the key (prefix of the full key string)
    /// </summary>
    public string KeyId { get; set; }

    /// <summary>
    /// permissions of the key
    /// </summary>
    public string[] Permissions { get; set; }
}
