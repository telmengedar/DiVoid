using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;

namespace Backend.tests.Fixtures;

/// <summary>Observes request-body access at the actual private HTTP boundary.</summary>
public sealed class TeamsApprovalProbe : IStartupFilter {
    int bodyReads;

    /// <summary>The observed private-route body read calls.</summary>
    public int BodyReads => bodyReads;

    /// <inheritdoc />
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app => {
        app.Use(async (context, invoke) => {
            if (context.Request.Path.StartsWithSegments("/i1/teams/approval-requests"))
                context.Request.Body = new TeamsApprovalReadStream(context.Request.Body, () => Interlocked.Increment(ref bodyReads));
            await invoke();
        });
        next(app);
    };
}
