using Pooshit.Reflection;

namespace Backend.Models.ScriptRequests;

/// <summary>A script request as it is read; who is neither its requester nor a releaser gets id, kind, state, times and path only.</summary>
[ReflectType]
public sealed class ScriptRequestDetails {
    /// <summary>The identifier.</summary>
    public long Id { get; set; }

    /// <summary><c>script</c> for a known script, otherwise the kind of the access, <c>http</c> or <c>postgres</c>.</summary>
    public string Kind { get; set; }

    /// <summary>The name of the known script or of the access.</summary>
    public string Script { get; set; }

    /// <summary>The script text which was requested.</summary>
    public string Text { get; set; }

    /// <summary>The declaration of the script which was requested.</summary>
    public string Declaration { get; set; }

    /// <summary>Whether text and declaration are those of the known script shipped with the running image, false for a free change.</summary>
    public bool? Shipped { get; set; }

    /// <summary>What a Yes to a free change or a request with files sends back, null otherwise.</summary>
    public string Checksum { get; set; }

    /// <summary>The parameter values by name.</summary>
    public Dictionary<string, string> Parameters { get; set; }

    /// <summary>The difference each workflow file makes; null without files and in a listing.</summary>
    public ScriptFileDifference[] Files { get; set; }

    /// <summary>The address showing what goes live.</summary>
    public string Link { get; set; }

    /// <summary>Why the run is asked for.</summary>
    public string Reason { get; set; }

    /// <summary>The user who asked.</summary>
    public long? RequesterId { get; set; }

    /// <summary>The subject which prefixes the answer.</summary>
    public string Subject { get; set; }

    /// <summary>When the request was made, UTC.</summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>Until when a decision is accepted, UTC.</summary>
    public DateTime ExpiresAt { get; set; }

    /// <summary>Where the request stands.</summary>
    public ScriptRequestState State { get; set; }

    /// <summary>The user who decided.</summary>
    public long? DecidedBy { get; set; }

    /// <summary>When it was decided, UTC.</summary>
    public DateTime? DecidedAt { get; set; }

    /// <summary>The reason of a refusal.</summary>
    public string Refusal { get; set; }

    /// <summary>The path of the page of this request in the web app.</summary>
    public string Path { get; set; }

    /// <summary>The exit code of the script, null when it did not end by itself.</summary>
    public int? ExitCode { get; set; }

    /// <summary>The kept output of the run: the first rows of a query, the numbers of a change, otherwise its end.</summary>
    public string Output { get; set; }

    /// <summary>When the run ended, UTC.</summary>
    public DateTime? FinishedAt { get; set; }
}
