using Backend.Models.Slack;
using Pooshit.Http;
using Pooshit.Http.Paths;

namespace Backend.Services.Slack;

/// <summary>The Slack Web API calls of the module.</summary>
public interface ISlackWebApi {
    /// <summary>Calls one read method of the Web API.</summary>
    /// <typeparam name="T">The answer of the method.</typeparam>
    /// <param name="method">The method name.</param>
    /// <param name="parameters">The query of the call.</param>
    /// <param name="budget">The time all lookups of one request share.</param>
    /// <param name="rateLimited">Receives the seconds Slack asks to wait, when it refuses the call for its rate.</param>
    /// <returns>Slack's answer, or <c>null</c> when Slack gave none in time.</returns>
    Task<T> GetAsync<T>(string method, QueryParameters parameters, CancellationToken budget, Action<int?> rateLimited = null)
        where T : SlackResponse;

    /// <summary>Calls one write method of the Web API once.</summary>
    /// <param name="method">The method name.</param>
    /// <param name="body">The request fields.</param>
    /// <param name="limit">The time the call may take.</param>
    /// <returns>Slack's response; a call without a response throws.</returns>
    Task<HttpResponseMessage> PostAsync(string method, Dictionary<string, object> body, CancellationToken limit);

    /// <summary>Sends the bytes of a new file to its upload address, without the bot token.</summary>
    /// <param name="address">The upload address Slack answered.</param>
    /// <param name="bytes">The file bytes.</param>
    /// <param name="length">The byte count.</param>
    /// <param name="limit">The time the call may take.</param>
    /// <returns>Slack's response; a call without a response throws.</returns>
    Task<HttpResponseMessage> UploadAsync(string address, Stream bytes, long length, CancellationToken limit);

    /// <summary>Asks for the bytes of a file with the bot token, only at Slack's file host over HTTPS and without redirects.</summary>
    /// <param name="address">The private address of the file.</param>
    /// <param name="limit">The time the call may take.</param>
    /// <returns>The unread response, or <c>null</c> when the address is not Slack's file host and nothing was sent.</returns>
    Task<HttpResponseMessage> DownloadAsync(string address, CancellationToken limit);
}
