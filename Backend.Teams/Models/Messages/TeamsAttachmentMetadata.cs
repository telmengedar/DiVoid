namespace Backend.Models.Messages;

/// <summary>Public attachment metadata, excluding content and URLs.</summary>
public sealed class TeamsAttachmentMetadata {
    /// <summary>The recipient-private capture classification facts.</summary>
    public TeamsAttachmentCaptureDiagnostics CaptureDiagnostics { get; set; }

    /// <summary>The original zero-based native attachment position.</summary>
    public int Index { get; set; }

    /// <summary>The byte availability, independent from supplied metadata.</summary>
    public string Availability { get; set; }

    /// <summary>The supplied media type.</summary>
    public string ContentType { get; set; }

    /// <summary>The supplied, untrusted attachment label.</summary>
    public string Name { get; set; }

    /// <summary>The safe download basename, independent of the supplied label.</summary>
    public string DownloadName { get; set; }

    /// <summary>The measured completed byte size, never provider-declared.</summary>
    public long? Size { get; set; }

    /// <summary>The exact completed byte digest.</summary>
    public string Sha256 { get; set; }

    /// <summary>The actual response or embedded MIME type.</summary>
    public string DownloadContentType { get; set; }

    /// <summary>The explicit unavailable reason.</summary>
    public string Reason { get; set; }

    /// <summary>The observed upstream HTTP status.</summary>
    public int? SourceStatus { get; set; }

    /// <summary>The initial local per-file byte bound.</summary>
    public long MaxBytes { get; set; } = 100_000_000;

    /// <summary>The initial local per-activity byte-bearing item bound.</summary>
    public int MaxCount { get; set; } = 10;
}

