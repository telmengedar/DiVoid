using Backend.Models.Users;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Backend.tests.Fixtures;

/// <summary>Disables an account after a request passed authorization and before its action runs.</summary>
/// <param name="database">The persistence holding the account.</param>
public sealed class TeamsAccountRevocation(TeamsRoutingDatabase database) : IAsyncActionFilter {
    /// <summary>The account to disable, or 0 to leave every account untouched.</summary>
    public long UserId { get; set; }

    /// <inheritdoc />
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next) {
        if (UserId != 0)
            await database.Entities.Update<User>().Set(user => user.Enabled == false).Where(user => user.Id == UserId).ExecuteAsync();
        await next();
    }
}
