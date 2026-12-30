using Backend.Extensions;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Backend.Models.Slack;
using Pooshit.Http;
using Pooshit.Http.Paths;
using Pooshit.Json;

namespace Backend.Services.Slack;

/// <inheritdoc />
public sealed class SlackWebApi : ISlackWebApi {
    /// <summary>The name of the HTTP client of the Web API.</summary>
    public const string ClientName = "SlackApi";
    const string Host = "https://slack.com/api";
    const string FileHost = "files.slack.com";
    readonly IHttpService http;
    readonly SlackOptions options;
    readonly ILogger<SlackWebApi> logger;

    /// <summary>Creates the Web API client.</summary>
    /// <param name="http">The transport without redirects.</param>
    /// <param name="options">The app credentials.</param>
    /// <param name="logger">The failure logger.</param>
    public SlackWebApi([FromKeyedServices(ClientName)] IHttpService http, SlackOptions options, ILogger<SlackWebApi> logger) {
        this.http = http;
        this.options = options;
        this.logger = logger;
    }

    /// <inheritdoc />
    public async Task<T> GetAsync<T>(string method, QueryParameters parameters, CancellationToken budget,
        Action<int?> rateLimited = null) where T : SlackResponse {
        try {
            using HttpRequestMessage request = new(HttpMethod.Get, Rest.PathQuery(parameters, Host, method));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.BotToken);
            using HttpResponseMessage response = await http.Send<HttpResponseMessage>(request, new HttpOptions { FollowRedirects = false }).WaitAsync(budget);
            if (response.IsSuccessStatusCode) {
                T answer = Json.Read<T>(await response.Content.ReadAsStringAsync(budget));
                if (answer is { Ok: false })
                    logger.LogWarning("event=slack.api.refused method={Method} error={Error}", method, answer.Error);
                return answer;
            }
            logger.LogWarning("event=slack.api.failed method={Method} status={Status}", method, (int)response.StatusCode);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
                rateLimited?.Invoke((int?)response.Headers.RetryAfter?.Delta?.TotalSeconds);
        } catch (Exception exception) {
            logger.LogWarning("event=slack.api.failed method={Method} exception={Exception}", method, exception.GetType().Name);
        }
        return null;
    }

    /// <inheritdoc />
    public async Task<HttpResponseMessage> PostAsync(string method, Dictionary<string, object> body, CancellationToken limit) {
        using HttpRequestMessage request = new(HttpMethod.Post, Rest.Path(Host, method));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.BotToken);
        request.Content = new StringContent(Json.WriteString(body.WithoutNullEntries()), Encoding.UTF8, "application/json");
        return await http.Send<HttpResponseMessage>(request, new HttpOptions { FollowRedirects = false }).WaitAsync(limit);
    }

    /// <inheritdoc />
    public async Task<HttpResponseMessage> UploadAsync(string address, Stream bytes, long length, CancellationToken limit) {
        using HttpRequestMessage request = new(HttpMethod.Post, address);
        request.Content = new StreamContent(bytes);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        request.Content.Headers.ContentLength = length;
        return await http.Send<HttpResponseMessage>(request, new HttpOptions { FollowRedirects = false }).WaitAsync(limit);
    }

    /// <inheritdoc />
    public async Task<HttpResponseMessage> DownloadAsync(string address, CancellationToken limit) {
        if (!Uri.TryCreate(address, UriKind.Absolute, out Uri url) || url.Scheme != Uri.UriSchemeHttps || url.Host != FileHost ||
            !url.IsDefaultPort || url.UserInfo.Length > 0)
            return null;
        using HttpRequestMessage request = new(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.BotToken);
        return await http.Send<HttpResponseMessage>(request,
            new HttpOptions { FollowRedirects = false, CompletionOption = HttpCompletionOption.ResponseHeadersRead }).WaitAsync(limit);
    }
}
