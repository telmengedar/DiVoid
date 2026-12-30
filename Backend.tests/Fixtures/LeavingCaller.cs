#nullable enable
using Backend.Services.NodeChanges;
using Backend.Services.Transactions;
using Microsoft.AspNetCore.Http;

namespace Backend.tests.Fixtures;

/// <summary>
/// lets the caller of a request leave while the request records a node change
/// </summary>
/// <param name="requests">access to the running request</param>
/// <param name="caller">cancellation of the client which sent the request</param>
/// <param name="patience">time the service gets to see the caller gone</param>
public sealed class LeavingCaller(IHttpContextAccessor requests, CancellationTokenSource caller, TimeSpan patience) : INodeChangeObserver {

    /// <inheritdoc />
    public async Task ObserveAsync(UnitOfWork work, NodeChange change) {
        HttpContext? request = requests.HttpContext;
        if (request == null)
            return;

        TaskCompletionSource gone = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using CancellationTokenRegistration aborted = request.RequestAborted.Register(gone.SetResult);
        caller.Cancel();
        await gone.Task.WaitAsync(patience);
    }
}
