namespace Backend.tests.Fixtures;

/// <summary>One request the stand-in API received.</summary>
/// <param name="Method">The verb.</param>
/// <param name="Target">The path with its query as received.</param>
/// <param name="Headers">The header lines.</param>
/// <param name="Body">The body.</param>
/// <param name="Connection">The number of the connection it came over.</param>
public sealed record ApiRequest(string Method, string Target, string[] Headers, string Body, int Connection);
