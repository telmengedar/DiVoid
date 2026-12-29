using System.Security.Claims;
using Backend.Models.ScriptRequests;
using Pooshit.AspNetCore.Services.Formatters.DataStream;

namespace Backend.Services.ScriptRequests;

/// <summary>Takes, shows and decides script requests.</summary>
public interface IScriptRequestService {

    /// <summary>Stores a request which waits for a decision.</summary>
    /// <param name="requesterId">The user who asks.</param>
    /// <param name="request">What to run.</param>
    /// <returns>The stored request.</returns>
    Task<ScriptRequestDetails> CreateAsync(long requesterId, ScriptRequestParameters request);

    /// <summary>Reads one request.</summary>
    /// <param name="id">The identifier.</param>
    /// <returns>The request.</returns>
    Task<ScriptRequestDetails> GetAsync(long id);

    /// <summary>Lists requests, the newest first unless a sort field is named.</summary>
    /// <param name="filter">States, paging and sorting.</param>
    /// <returns>The page of requests.</returns>
    AsyncPageResponseWriter<ScriptRequestDetails> List(ScriptRequestFilter filter);

    /// <summary>Says No to a waiting request and tells the requester.</summary>
    /// <param name="caller">The principal of the request which decides.</param>
    /// <param name="id">The identifier.</param>
    /// <param name="reason">The optional reason.</param>
    /// <returns>The refused request.</returns>
    Task<ScriptRequestDetails> RefuseAsync(ClaimsPrincipal caller, long id, string reason);

    /// <summary>Ends every waiting request whose time is up and tells the requesters.</summary>
    /// <param name="ct">The cancellation of the work.</param>
    /// <returns>Task to await.</returns>
    Task ExpireAsync(CancellationToken ct);
}
