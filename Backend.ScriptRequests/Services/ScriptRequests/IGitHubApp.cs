using Backend.Models.ScriptRequests;

namespace Backend.Services.ScriptRequests;

/// <summary>Gives runs their access to GitHub.</summary>
public interface IGitHubApp {

    /// <summary>Whether an app and its key are configured.</summary>
    bool Configured { get; }

    /// <summary>Creates a token for one repository.</summary>
    /// <param name="repository">The repository as owner/name.</param>
    /// <param name="workflows">Whether the token carries the right to change workflow files.</param>
    /// <param name="ct">Cancels the calls to GitHub.</param>
    /// <returns>The repository with its token.</returns>
    Task<ScriptCheckout> CheckoutAsync(string repository, GitHubWorkflowsRight workflows, CancellationToken ct);

    /// <summary>Ends the validity of a token.</summary>
    /// <param name="checkout">The checkout holding the token.</param>
    /// <param name="ct">Cancels the call to GitHub.</param>
    /// <returns>Task to await.</returns>
    Task RevokeAsync(ScriptCheckout checkout, CancellationToken ct);
}
