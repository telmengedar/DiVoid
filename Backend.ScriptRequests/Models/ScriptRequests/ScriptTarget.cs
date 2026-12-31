namespace Backend.Models.ScriptRequests;

/// <summary>The part of an access which a request freezes, without secrets and token endpoint.</summary>
public sealed class ScriptTarget {
    /// <summary>The name of the access.</summary>
    public string Name { get; set; }

    /// <summary>What the page calls the access.</summary>
    public string Description { get; set; }

    /// <summary>The origin the calls go to, null for a database.</summary>
    public string Address { get; set; }

    /// <summary>The user the calls or queries are made as, null without one.</summary>
    public string User { get; set; }

    /// <summary>The allowed calls.</summary>
    public ScriptAccessPath[] Paths { get; set; }

    /// <summary>The server of the database, null for an API.</summary>
    public string Host { get; set; }

    /// <summary>The port of the database server, null for an API.</summary>
    public int? Port { get; set; }

    /// <summary>The database, null for an API.</summary>
    public string Database { get; set; }

    /// <summary>What the login of the database may do, null for an API.</summary>
    public string Rights { get; set; }
}
