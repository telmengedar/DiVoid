namespace Backend.Models.Messages;

/// <summary>Fixed capture facts without private source capabilities.</summary>
public sealed class TeamsAttachmentCaptureDiagnostics {
    /// <summary>Whether the retained conversation is personal.</summary>
    public bool PersonalConversation { get; set; }

    /// <summary>Whether the descriptor declares native file download information.</summary>
    public bool DownloadInfoDescriptor { get; set; }

    /// <summary>Whether the descriptor supplies a string download URL.</summary>
    public bool DownloadUrlPresent { get; set; }

    /// <summary>Whether the supplied URL has a qualified HTTPS SharePoint host.</summary>
    public bool? QualifiedDownloadHost { get; set; }

    /// <summary>Whether a parseable URL contains nonempty decoded temporary authentication.</summary>
    public bool? NonemptyTempauth { get; set; }

    /// <summary>Whether the parent has completed descriptor seeding.</summary>
    public bool CapturesSeeded { get; set; }

    /// <summary>Whether a persisted capture row exists.</summary>
    public bool CaptureRowPresent { get; set; }

    /// <summary>The bounded stored fetch class.</summary>
    public string FetchClass { get; set; }

    /// <summary>The stored claim count, when a capture row exists.</summary>
    public int? Attempts { get; set; }
}
