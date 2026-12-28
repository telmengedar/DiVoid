using Backend.Models.GoogleCloudAlerts;

namespace Backend.Services.GoogleCloudAlerts;

/// <summary>Turns alerts into inbox messages, one per change of an incident.</summary>
public interface IGoogleCloudAlertService {

    /// <summary>Delivers an alert unless its state of the incident is already known.</summary>
    /// <param name="authorId">The user who sent the alert, author of the message.</param>
    /// <param name="alert">The read alert.</param>
    /// <param name="cancellationToken">Cancellation of the request.</param>
    /// <returns>What the delivered message reports, null when no message was due.</returns>
    Task<GoogleCloudAlertNotice?> ReceiveAsync(long authorId, GoogleCloudAlert alert, CancellationToken cancellationToken);
}
