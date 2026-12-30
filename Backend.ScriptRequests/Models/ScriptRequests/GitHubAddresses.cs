namespace Backend.Models.ScriptRequests;

/// <summary>Where GitHub is reached.</summary>
/// <param name="Api">The address of the REST API.</param>
/// <param name="Git">The address repositories are cloned from, without owner and name.</param>
public sealed record GitHubAddresses(string Api = "https://api.github.com", string Git = "https://github.com");
