namespace Backend.Models.ScriptRequests;

/// <summary>The repository a run works in.</summary>
/// <param name="Address">The address it is cloned from.</param>
/// <param name="Token">The token which gives access to it.</param>
public sealed record ScriptCheckout(string Address, string Token);
