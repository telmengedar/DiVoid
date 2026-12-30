using Microsoft.AspNetCore.Mvc.Filters;

namespace Backend.tests.Fixtures;

/// <summary>
/// reports when a controller action first waits and when it ends
/// </summary>
public sealed class ActionSignal : IAsyncActionFilter {
    readonly TaskCompletionSource waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly TaskCompletionSource ended = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// completes when the action returned control for the first time
    /// </summary>
    public Task Waiting => waiting.Task;

    /// <summary>
    /// completes when the action is over
    /// </summary>
    public Task Ended => ended.Task;

    /// <inheritdoc />
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next) {
        Task<ActionExecutedContext> action = next();
        waiting.TrySetResult();
        await action;
        ended.TrySetResult();
    }
}
