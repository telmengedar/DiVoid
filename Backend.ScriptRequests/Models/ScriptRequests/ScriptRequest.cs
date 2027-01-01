using Pooshit.Ocelot.Entities.Attributes;

namespace Backend.Models.ScriptRequests;

/// <summary>A request to run a known script, holding its own copy of everything the run uses.</summary>
public sealed class ScriptRequest {
    /// <summary>The identifier.</summary>
    [PrimaryKey, AutoIncrement]
    public long Id { get; set; }

    /// <summary>The name of the known script.</summary>
    public string Script { get; set; }

    /// <summary>The script text at the time of the request.</summary>
    public string Text { get; set; }

    /// <summary>The whole declaration of the script at the time of the request.</summary>
    public string Declaration { get; set; }

    /// <summary>The parameter values as a JSON object.</summary>
    public string Parameters { get; set; }

    /// <summary>The workflow files as a JSON list, null when the script takes none.</summary>
    public string Files { get; set; }

    /// <summary>The address showing what goes live, null when the script declares none.</summary>
    public string Link { get; set; }

    /// <summary>Why the run is asked for.</summary>
    public string Reason { get; set; }

    /// <summary>The user who asked.</summary>
    public long RequesterId { get; set; }

    /// <summary>The subject which prefixes the answer, null without one.</summary>
    public string Subject { get; set; }

    /// <summary>When the request was made, UTC.</summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>Until when a decision is accepted, UTC.</summary>
    public DateTime ExpiresAt { get; set; }

    /// <summary>Where the request stands.</summary>
    [Index("state"), DefaultValue(0)]
    public ScriptRequestState State { get; set; }

    /// <summary>The user who decided, null without a decision.</summary>
    public long? DecidedBy { get; set; }

    /// <summary>When it was decided, UTC, null without a decision.</summary>
    public DateTime? DecidedAt { get; set; }

    /// <summary>The reason of a refusal, null without one.</summary>
    public string Refusal { get; set; }

    /// <summary>The exit code of the script, null when it did not end by itself.</summary>
    public int? ExitCode { get; set; }

    /// <summary>The kept output of the run: the first rows of a query, the numbers of a change, otherwise its end.</summary>
    public string Output { get; set; }

    /// <summary>When the run ended, UTC.</summary>
    public DateTime? FinishedAt { get; set; }
}
