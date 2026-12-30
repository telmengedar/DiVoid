namespace Backend.Models.ScriptRequests;

/// <summary>A configured API which free changes are sent to.</summary>
public sealed class ScriptAccess {
    /// <summary>The kind of change the access takes, <c>http</c>.</summary>
    public string Kind { get; set; }

    /// <summary>What the page calls the access.</summary>
    public string Description { get; set; }

    /// <summary>The https origin the calls go to.</summary>
    public string Address { get; set; }

    /// <summary>The https address of the OAuth token endpoint.</summary>
    public string TokenAddress { get; set; }

    /// <summary>The OAuth client.</summary>
    public string ClientId { get; set; }

    /// <summary>The secret of the client.</summary>
    public string ClientSecret { get; set; }

    /// <summary>The user a token is asked for, the client alone without one.</summary>
    public string User { get; set; }

    /// <summary>The password of the user.</summary>
    public string Password { get; set; }

    /// <summary>The allowed calls; nothing is allowed without one.</summary>
    public ScriptAccessPath[] Paths { get; set; } = [];
}
