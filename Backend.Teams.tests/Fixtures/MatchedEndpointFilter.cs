using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;

namespace Backend.tests.Fixtures;

/// <summary>Records which endpoint the router picked for the last request.</summary>
public sealed class MatchedEndpointFilter : IStartupFilter {

    /// <summary>The endpoint of the last request, null when none matched.</summary>
    public Endpoint? Last { get; private set; }

    /// <inheritdoc />
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app => {
        app.Use(async (context, following) => {
            await following(context);
            Last = context.GetEndpoint();
        });
        next(app);
    };
}
