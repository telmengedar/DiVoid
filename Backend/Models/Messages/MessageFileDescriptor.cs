using Backend.Formatters;

namespace Backend.Models.Messages;

/// <summary>The immutable exact staged-file identity.</summary>
[AcceptedReadFields("stage", "expiresAt", "consentCardActivityId", "uploadConfirmed", "finalActivityId", "errorStage", "errorCode")]
public class MessageFileDescriptor {
    /// <summary>The requested basename.</summary>
    public string Name { get; set; }

    /// <summary>The supplied MIME type.</summary>
    public string ContentType { get; set; }

    /// <summary>The measured byte count.</summary>
    public long Size { get; set; }

    /// <summary>The lowercase SHA256 digest.</summary>
    public string Sha256 { get; set; }
}
