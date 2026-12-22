namespace Backend.Models.Messages;

/// <summary>The committed protocol observation outcome.</summary>
public sealed class TeamsActivityProtocol {
    /// <summary>The intended native HTTP status.</summary>
    public int Status { get; set; }

    /// <summary>The explicit observed or unsupported outcome.</summary>
    public string Outcome { get; set; }
}
