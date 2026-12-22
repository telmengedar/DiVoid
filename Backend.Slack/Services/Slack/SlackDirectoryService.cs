using System.Net;
using Backend.Errors.Exceptions;
using Backend.Models.Slack;
using Pooshit.Http.Paths;

namespace Backend.Services.Slack;

/// <inheritdoc />
/// <param name="sends">The sender check.</param>
/// <param name="api">The Web API.</param>
/// <param name="clock">The source of the list time limit.</param>
public sealed class SlackDirectoryService(ISlackSendService sends, ISlackWebApi api, TimeProvider clock) : ISlackDirectoryService {
    const int DefaultCount = 50;
    const int MaximumCount = 500;
    static readonly TimeSpan LookupLimit = TimeSpan.FromSeconds(5);

    /// <inheritdoc />
    public async Task<SlackTargetPage> ListTargetsAsync(long callerId, int? count, string cursor,
        CancellationToken cancellationToken) {
        SlackConversationListResponse answer = await ReadAsync<SlackConversationListResponse>(callerId, "users.conversations", count, cursor,
            cancellationToken, new QueryParameter("types", "public_channel,private_channel,mpim,im"), new QueryParameter("exclude_archived", "true"));
        return new SlackTargetPage {
            Result = (answer.Channels ?? []).Select(conversation => new SlackTargetDetails {
                ConversationId = conversation.Id,
                Type = conversation.IsIm == true ? "im"
                    : conversation.IsMpim == true ? "mpim"
                    : conversation.IsPrivate == true ? "private_channel" : "public_channel",
                Name = conversation.Name,
                UserId = conversation.User
            }).ToArray(),
            Continue = Next(answer.ResponseMetadata)
        };
    }

    /// <inheritdoc />
    public async Task<SlackPersonPage> ListPeopleAsync(long callerId, int? count, string cursor,
        CancellationToken cancellationToken) {
        SlackUserListResponse answer = await ReadAsync<SlackUserListResponse>(callerId, "users.list", count, cursor, cancellationToken);
        return new SlackPersonPage {
            Result = (answer.Members ?? [])
                .Where(user => user.Deleted != true && user.IsBot != true && user.Id != "USLACKBOT")
                .Select(user => new SlackPersonDetails {
                    UserId = user.Id,
                    Name = user.Name,
                    DisplayName = user.Profile?.DisplayName,
                    RealName = user.RealName ?? user.Profile?.RealName
                }).ToArray(),
            Continue = Next(answer.ResponseMetadata)
        };
    }

    async Task<T> ReadAsync<T>(long callerId, string method, int? count, string cursor, CancellationToken cancellationToken,
        params QueryParameter[] fixedParameters) where T : SlackResponse {
        await sends.AuthorizeAsync(callerId);
        List<QueryParameter> parameters = new(fixedParameters) {
            new QueryParameter("limit", (count is > 0 ? Math.Min(count.Value, MaximumCount) : DefaultCount).ToString())
        };
        if (!string.IsNullOrEmpty(cursor))
            parameters.Add(new QueryParameter("cursor", cursor));
        using CancellationTokenSource timeout = new(LookupLimit, clock);
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        SlackSendException limited = null;
        T answer = await api.GetAsync<T>(method, new QueryParameters(parameters.ToArray()), limit.Token,
            retryAfter => limited = new SlackSendException(HttpStatusCode.TooManyRequests, "slack_rate_limited",
                "Slack is rate limiting the list; ask again later.") { SlackCode = "ratelimited", RetryAfter = retryAfter });
        if (limited != null)
            throw limited;
        return answer is { Ok: true }
            ? answer
            : throw new SlackSendException(HttpStatusCode.BadGateway, "slack_unavailable", "Slack did not answer the list.") { SlackCode = answer?.Error };
    }

    static string Next(SlackResponseMetadata metadata) => string.IsNullOrEmpty(metadata?.NextCursor) ? null : metadata.NextCursor;
}
