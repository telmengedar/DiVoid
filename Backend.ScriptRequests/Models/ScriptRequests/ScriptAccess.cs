namespace Backend.Models.ScriptRequests;

/// <summary>A configured API which free changes are sent to, or a database which queries read or change.</summary>
public sealed class ScriptAccess {
    /// <summary>The kind of the access, <c>http</c> or <c>postgres</c>.</summary>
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

    /// <summary>The login of a database, or the user a token is asked for, the client alone without one.</summary>
    public string User { get; set; }

    /// <summary>The password of the user.</summary>
    public string Password { get; set; }

    /// <summary>The server of the database.</summary>
    public string Host { get; set; }

    /// <summary>The port of the database server.</summary>
    public int Port { get; set; }

    /// <summary>The database.</summary>
    public string Database { get; set; }

    /// <summary>What the login of a database may do, <c>read</c> or <c>change</c>.</summary>
    public string Rights { get; set; }

    /// <summary>The allowed calls; nothing is allowed without one.</summary>
    public ScriptAccessPath[] Paths { get; set; } = [];
}
