using Pooshit.Ocelot.Entities.Attributes;

namespace Backend.Models.Messages;

/// <summary>Private durable byte capture owned by one original attachment index.</summary>
public sealed class TeamsAttachmentCapture {
    /// <summary>The observation/index identity.</summary>
    [PrimaryKey, Size(80)]
    public string Key { get; set; }

    /// <summary>The parent observation.</summary>
    [Index("observation")]
    public long MessageId { get; set; }

    /// <summary>The unchanged native index.</summary>
    public int NativeIndex { get; set; }

    /// <summary>The frozen embedded, inline or personal fetch class.</summary>
    public string FetchClass { get; set; }

    /// <summary>The private original locator or embedded base64.</summary>
    public string Locator { get; set; }

    /// <summary>The authenticated original service base.</summary>
    public string ServiceUrl { get; set; }

    /// <summary>The pending, capturing, captured or unavailable state.</summary>
    [Index("due")]
    public string State { get; set; }

    /// <summary>The safe diagnostic category.</summary>
    public string Reason { get; set; }

    /// <summary>The isolated attempt identity.</summary>
    public string AttemptId { get; set; }

    /// <summary>The number of attempted safe reads.</summary>
    [DefaultValue(0)]
    public int Attempts { get; set; }

    /// <summary>The next attempt time.</summary>
    public long DueAt { get; set; }

    /// <summary>The claim deadline.</summary>
    [DefaultValue(0)]
    public long LeaseUntil { get; set; }

    /// <summary>The measured completed byte length.</summary>
    public long? Size { get; set; }

    /// <summary>The completed exact-byte SHA256.</summary>
    public string Sha256 { get; set; }

    /// <summary>The completed chunk count.</summary>
    [DefaultValue(0)]
    public int ChunkCount { get; set; }

    /// <summary>The safe suggested basename.</summary>
    public string DownloadName { get; set; }

    /// <summary>The measured response or embedded MIME type.</summary>
    public string ContentType { get; set; }

    /// <summary>The actual upstream status, when received.</summary>
    public int? SourceStatus { get; set; }
}
