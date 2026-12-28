using Pooshit.Reflection;

namespace Backend.Models.GoogleCloudAlerts;

/// <summary>Where the alerts of Google Cloud Monitoring are delivered.</summary>
[ReflectType]
public class GoogleCloudAlertRecipient {

    /// <summary>The user who receives the alerts.</summary>
    public long UserId { get; set; }

    /// <summary>The tag the subject of an alert message starts with.</summary>
    public string Tag { get; set; }
}
