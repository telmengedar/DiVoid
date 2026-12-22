namespace Backend.Services.Slack;

/// <summary>Turns verified Slack events into inbox messages.</summary>
public interface ISlackIngestService {
    /// <summary>Delivers or drops one verified event.</summary>
    /// <param name="request">The fields of the verified event callback.</param>
    /// <param name="body">The verified request body.</param>
    /// <param name="cancellationToken">The incoming request cancellation.</param>
    /// <returns>Whether the event is settled; <c>false</c> asks Slack to send it again.</returns>
    Task<bool> ReceiveAsync(Dictionary<string, object> request, string body, CancellationToken cancellationToken);
}
