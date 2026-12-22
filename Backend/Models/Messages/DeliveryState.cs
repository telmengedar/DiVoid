namespace Backend.Models.Messages;

/// <summary>The persisted state of one external delivery.</summary>
public enum DeliveryState {
    /// <summary>No delivery has been attempted.</summary>
    Pending,
    /// <summary>An external attempt is in progress or requires reconciliation.</summary>
    Sending,
    /// <summary>The channel confirmed acceptance.</summary>
    Sent,
    /// <summary>A definitive rejection permits an explicit retry.</summary>
    Failed,
    /// <summary>The external outcome requires reconciliation.</summary>
    Unknown
}
