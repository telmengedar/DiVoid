namespace Backend.Models.Messages;

/// <summary>A disclosed private-field substitution in the recipient content view.</summary>
public sealed class TeamsContentOmission {
    /// <summary>The JSON pointer of the substituted content.</summary>
    public string Path { get; set; }

    /// <summary>The private capability or credential classification.</summary>
    public string Reason { get; set; }

    /// <summary>The replacement marker or message/index handle.</summary>
    public string Replacement { get; set; }
}
