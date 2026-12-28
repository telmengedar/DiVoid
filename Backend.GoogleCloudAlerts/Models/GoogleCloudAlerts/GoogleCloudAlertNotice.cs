namespace Backend.Models.GoogleCloudAlerts;

/// <summary>What an inbox message about an alert reports.</summary>
public enum GoogleCloudAlertNotice {
    /// <summary>An incident opened.</summary>
    Open,

    /// <summary>An incident closed.</summary>
    Closed,

    /// <summary>A closed incident opened again.</summary>
    Reopened,

    /// <summary>The channel was tested.</summary>
    Test
}
