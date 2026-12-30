namespace Backend.Models.ScriptRequests;

/// <summary>The deployment configuration of script requests (section <c>Scripts</c>).</summary>
public sealed class ScriptRequestOptions {
    /// <summary>The ids of the users who may decide.</summary>
    public long[] Releasers { get; set; } = [];

    /// <summary>The id of the GitHub app whose tokens runs use.</summary>
    public string GitHubAppId { get; set; }

    /// <summary>The private key of the GitHub app as PEM.</summary>
    public string GitHubPrivateKey { get; set; }

    /// <summary>The APIs free changes are sent to, by name.</summary>
    public Dictionary<string, ScriptAccess> Access { get; set; } = [];
}
