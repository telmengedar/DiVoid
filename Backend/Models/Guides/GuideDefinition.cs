namespace Backend.Models.Guides;

/// <summary>
/// entry of the manifest of a guide directory
/// </summary>
public class GuideDefinition {

    /// <summary>
    /// identifies the guide across versions
    /// </summary>
    public string Key { get; set; }

    /// <summary>
    /// name of the node
    /// </summary>
    public string Name { get; set; }

    /// <summary>
    /// type of the node
    /// </summary>
    public string Type { get; set; }

    /// <summary>
    /// file in the directory holding the markdown text
    /// </summary>
    public string File { get; set; }

    /// <summary>
    /// whether the text is the onboarding page
    /// </summary>
    public bool Onboarding { get; set; }
}
