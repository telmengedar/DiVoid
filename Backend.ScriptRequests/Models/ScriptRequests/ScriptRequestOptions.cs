namespace Backend.Models.ScriptRequests;

/// <summary>The deployment configuration of script requests (section <c>Scripts</c>).</summary>
public sealed class ScriptRequestOptions {
    /// <summary>The ids of the users who may decide.</summary>
    public long[] Releasers { get; set; } = [];
}
