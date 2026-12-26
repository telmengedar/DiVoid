namespace Backend.Models.Guides;

/// <summary>
/// memory of what an import wrote for one guide
/// </summary>
public class GuideRecord {

    /// <summary>
    /// key of the guide
    /// </summary>
    public string Key { get; set; }

    /// <summary>
    /// node the guide was written to
    /// </summary>
    public long NodeId { get; set; }

    /// <summary>
    /// hash of the text last written
    /// </summary>
    public string Fingerprint { get; set; }
}
