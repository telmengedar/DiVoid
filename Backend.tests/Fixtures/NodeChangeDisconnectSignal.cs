using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;

namespace Backend.tests.Fixtures;

/// <summary>Signals that the server has finished a request its client aborted.</summary>
internal sealed class NodeChangeDisconnectSignal : IStartupFilter {
    internal TaskCompletionSource Completed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <inheritdoc />
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app => {
        app.Use(async (context, invoke) => {
            await invoke();
            if (context.RequestAborted.IsCancellationRequested)
                Completed.TrySetResult();
        });
        next(app);
    };
}
