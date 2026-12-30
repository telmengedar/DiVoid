namespace Backend.tests.Fixtures;

/// <summary>How the stand-in API answers a request.</summary>
/// <param name="Status">The status.</param>
/// <param name="Body">The body.</param>
/// <param name="Location">The redirect target.</param>
/// <param name="Drop">Closes the connection without an answer.</param>
/// <param name="Hang">Never answers and waits until the caller gives up.</param>
/// <param name="Raw">Sends this text as the whole answer and closes the connection.</param>
public sealed record ApiAnswer(int Status = 200, string Body = "", string? Location = null, bool Drop = false, bool Hang = false,
    string? Raw = null);
