namespace Backend.Models.Messages;

/// <summary>A supplied native account, never inferred from message text.</summary>
public class TeamsAccountMetadata {
    /// <summary>The Teams channel account ID.</summary>
    public string Id { get; set; }

    /// <summary>The optional directory object ID.</summary>
    public string AadObjectId { get; set; }

    /// <summary>The supplied, untrusted display label.</summary>
    public string Name { get; set; }
}
