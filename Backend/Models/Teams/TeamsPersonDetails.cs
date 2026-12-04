namespace Backend.Models.Teams;

/// <summary>Public supplied Teams observation metadata.</summary>
public sealed class TeamsPersonDetails {
    /// <summary>The opaque Teams channel account ID.</summary>
    public string UserId { get; set; }

    /// <summary>The last supplied directory object ID.</summary>
    public string AadObjectId { get; set; }

    /// <summary>The last supplied untrusted display label.</summary>
    public string DisplayName { get; set; }

    /// <summary>The latest server observation in UTC.</summary>
    public DateTime LastSeen { get; set; }
}
