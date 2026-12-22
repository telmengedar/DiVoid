using Backend.Models.Messages;

namespace Backend.Models.Teams;

/// <summary>The safe file-transfer stage, distinct from final Connector acceptance.</summary>
public sealed class TeamsFileReceipt : MessageFileDescriptor {
    /// <summary>The durable file stage.</summary>
    public string Stage { get; set; }

    /// <summary>The original local byte deadline.</summary>
    public long ExpiresAt { get; set; }

    /// <summary>The consent prompt confirmation.</summary>
    public string ConsentCardActivityId { get; set; }

    /// <summary>Whether the exact upload was confirmed.</summary>
    public bool UploadConfirmed { get; set; }

    /// <summary>The final file-info confirmation.</summary>
    public string FinalActivityId { get; set; }

    /// <summary>The uncertain or rejected stage.</summary>
    public string ErrorStage { get; set; }

    /// <summary>The safe failure code.</summary>
    public string ErrorCode { get; set; }
}
