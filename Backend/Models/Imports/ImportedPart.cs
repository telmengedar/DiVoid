namespace Backend.Models.Imports;

/// <summary>
/// last release of a part which was imported
/// </summary>
public class ImportedPart {

    /// <summary>
    /// name of the part
    /// </summary>
    public string Part { get; set; }

    /// <summary>
    /// time of the release as ticks
    /// </summary>
    public long ReleasedAt { get; set; }

    /// <summary>
    /// checksum of the release mark
    /// </summary>
    public string Release { get; set; }
}
