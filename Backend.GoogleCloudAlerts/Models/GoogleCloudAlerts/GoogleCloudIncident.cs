using Pooshit.Ocelot.Entities.Attributes;

namespace Backend.Models.GoogleCloudAlerts;

/// <summary>The last reported state of one incident.</summary>
public sealed class GoogleCloudIncident {
    /// <summary>The incident of Google Cloud Monitoring.</summary>
    [Unique("incident"), Size(128)]
    public string IncidentId { get; set; }

    /// <summary>Whether it was closed.</summary>
    [DefaultValue(0)]
    public bool Closed { get; set; }

    /// <summary>The end in UTC Unix seconds, 0 while open or unknown.</summary>
    [DefaultValue(0)]
    public long ClosedAt { get; set; }
}
