namespace Backend.Services.Slack;

/// <summary>Turns verified Slack events and clicks into inbox messages.</summary>
public interface ISlackIngestService {
    /// <summary>Delivers or drops one verified event.</summary>
    /// <param name="request">The fields of the verified event callback.</param>
    /// <param name="body">The verified request body.</param>
    /// <param name="cancellationToken">The incoming request cancellation.</param>
    /// <returns>Whether the event is settled; <c>false</c> asks Slack to send it again.</returns>
    Task<bool> ReceiveAsync(Dictionary<string, object> request, string body, CancellationToken cancellationToken);

    /// <summary>Delivers or drops one verified interaction.</summary>
    /// <param name="request">The fields of the verified interaction.</param>
    /// <param name="payload">The verified interaction as JSON.</param>
    /// <param name="cancellationToken">The incoming request cancellation.</param>
    /// <returns>Whether the interaction is settled; <c>false</c> means nothing could be decided.</returns>
    Task<bool> ReceiveInteractionAsync(Dictionary<string, object> request, string payload, CancellationToken cancellationToken);
}
