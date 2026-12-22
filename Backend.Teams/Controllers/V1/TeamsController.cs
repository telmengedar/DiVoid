using Backend.Auth;
using Backend.Models.Teams;
using Backend.Services.Teams;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Pooshit.AspNetCore.Services.Data;
using Pooshit.AspNetCore.Services.Formatters.DataStream;

namespace Backend.Controllers.V1;

/// <summary>Recipient-scoped supplied Teams observations; these do not grant send authority.</summary>
[ApiController, Route("api/teams"), Authorize(Policy = "read")]
public sealed class TeamsController(ITeamsDirectoryService directory, ITeamsSendService sends) : ControllerBase {
    /// <summary>Lists the caller's known targets, with nullable supplied labels and observed membership.</summary>
    /// <param name="filter">Public fields, sort and paging controls.</param>
    /// <param name="ct">Request cancellation.</param>
    /// <returns>The standard scoped target page.</returns>
    [HttpGet("targets")]
    [ProducesResponseType(200)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    [ProducesResponseType(403)]
    [ProducesResponseType(404)]
    public Task<AsyncPageResponseWriter<TeamsTargetDetails>> Targets([FromQuery] ListFilter filter, CancellationToken ct) =>
        directory.ListTargets(User.GetDivoidUserId(), filter, ct);

    /// <summary>Lists the caller's known account IDs and nullable supplied display labels.</summary>
    /// <param name="filter">Public fields, sort and paging controls.</param>
    /// <param name="ct">Request cancellation.</param>
    /// <returns>The standard scoped people page.</returns>
    [HttpGet("people")]
    [ProducesResponseType(200)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    [ProducesResponseType(403)]
    [ProducesResponseType(404)]
    public Task<AsyncPageResponseWriter<TeamsPersonDetails>> People([FromQuery] ListFilter filter, CancellationToken ct) =>
        directory.ListPeople(User.GetDivoidUserId(), filter, ct);

    /// <summary>Reads one caller-owned free-send receipt without creating an attempt.</summary>
    /// <param name="sendId">The saved logical-send UUID.</param>
    /// <returns>The safe durable receipt.</returns>
    [HttpGet("messages/{sendId:guid}")]
    [ProducesResponseType(200)]
    [ProducesResponseType(401)]
    [ProducesResponseType(403)]
    [ProducesResponseType(404)]
    [ProducesResponseType(503)]
    public Task<TeamsSendReceipt> SendReceipt(Guid sendId) => sends.GetSendAsync(User.GetDivoidUserId(), sendId);

    /// <summary>Lists the Teams channel metadata of the caller's own inbox messages among the requested ids.</summary>
    /// <param name="messageId">The requested inbox message identifiers, at most 500.</param>
    /// <param name="filter">Public fields, sort and paging controls.</param>
    /// <param name="ct">Request cancellation.</param>
    /// <returns>The recipient-scoped standard page; ids of other recipients or non-Teams messages are absent.</returns>
    [HttpGet("inbox-messages")]
    [ProducesResponseType(200)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    [ProducesResponseType(403)]
    public Task<AsyncPageResponseWriter<TeamsInboxMessageDetails>> InboxMessages([FromQuery] long[] messageId, [FromQuery] ListFilter filter, CancellationToken ct) =>
        directory.ListInboxMessages(User.GetDivoidUserId(), messageId, filter, ct);
}
