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
    /// <param name="caller">The principal who reads; only the requester and a releaser get the content.</param>
    /// <param name="id">The identifier.</param>
    /// <returns>The request.</returns>
    Task<ScriptRequestDetails> GetAsync(ClaimsPrincipal caller, long id);

    /// <summary>Lists requests, the newest first unless a sort field is named.</summary>
    /// <param name="caller">The principal who reads; only the requester of a request and a releaser get its content.</param>
    /// <param name="filter">States, paging and sorting.</param>
    /// <returns>The page of requests.</returns>
    AsyncPageResponseWriter<ScriptRequestDetails> List(ClaimsPrincipal caller, ScriptRequestFilter filter);

    /// <summary>Says No to a waiting request and tells the requester.</summary>
    /// <param name="caller">The principal of the request which decides.</param>
    /// <param name="id">The identifier.</param>
    /// <param name="reason">The optional reason.</param>
    /// <returns>The refused request.</returns>
    Task<ScriptRequestDetails> RefuseAsync(ClaimsPrincipal caller, long id, string reason);

    /// <summary>Says Yes to a waiting request and starts its script or its calls once.</summary>
    /// <param name="caller">The principal of the request which decides.</param>
    /// <param name="id">The identifier.</param>
    /// <param name="checksum">The checksum a free change or a request with files was read with, not looked at otherwise.</param>
    /// <returns>The running request.</returns>
    Task<ScriptRequestDetails> ApproveAsync(ClaimsPrincipal caller, long id, string checksum);

    /// <summary>Takes a waiting request back without a decision or a message.</summary>
    /// <param name="requesterId">The user who takes it back, who has to be the one who asked.</param>
    /// <param name="id">The identifier.</param>
    /// <returns>The withdrawn request.</returns>
    Task<ScriptRequestDetails> WithdrawAsync(long requesterId, long id);

    /// <summary>Removes the stored result of a request which does not run.</summary>
    /// <param name="caller">The principal of the request, a releaser in a browser login.</param>
    /// <param name="id">The identifier.</param>
    /// <returns>The request without its result.</returns>
    Task<ScriptRequestDetails> EmptyOutputAsync(ClaimsPrincipal caller, long id);

    /// <summary>Stores the progress of a running request.</summary>
    /// <param name="id">The identifier.</param>
    /// <param name="progress">What happened so far.</param>
    /// <returns>False when the request does not run.</returns>
    Task<bool> NoteAsync(long id, string progress);

    /// <summary>Stores how the run of a request ended and tells the requester.</summary>
    /// <param name="id">The identifier.</param>
    /// <param name="outcome">How it ended.</param>
    /// <returns>Task to await.</returns>
    Task FinishAsync(long id, ScriptOutcome outcome);

    /// <summary>Ends every overdue request, waiting or running, and tells the requesters.</summary>
    /// <param name="ct">The cancellation of the work.</param>
    /// <returns>Task to await.</returns>
    Task ExpireAsync(CancellationToken ct);
}
