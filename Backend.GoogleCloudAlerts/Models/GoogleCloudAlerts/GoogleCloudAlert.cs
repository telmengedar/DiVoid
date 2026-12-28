namespace Backend.Models.GoogleCloudAlerts;

/// <summary>The fields read from one alert, the texts except the address each on one line and bounded in length.</summary>
public sealed class GoogleCloudAlert {
    /// <summary>The incident of Google Cloud Monitoring.</summary>
    public string IncidentId { get; set; }

    /// <summary>Whether the incident is closed.</summary>
    public bool Closed { get; set; }

    /// <summary>Whether the call is a test of the channel.</summary>
    public bool Test { get; set; }

    /// <summary>The start in UTC Unix seconds, 0 when unknown.</summary>
    public long StartedAt { get; set; }

    /// <summary>The end in UTC Unix seconds, 0 when unknown.</summary>
    public long EndedAt { get; set; }

    /// <summary>The name of the alerting policy.</summary>
    public string Policy { get; set; }

    /// <summary>The name of the condition.</summary>
    public string Condition { get; set; }

    /// <summary>The labels of the monitored resource and of the metric.</summary>
    public string[] Labels { get; set; }

    /// <summary>The severity of the policy.</summary>
    public string Severity { get; set; }

    /// <summary>The generated description of the incident.</summary>
    public string Summary { get; set; }

    /// <summary>The address of the incident as sent.</summary>
    public string Url { get; set; }
}
