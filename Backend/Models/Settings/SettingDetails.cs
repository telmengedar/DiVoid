using Pooshit.Reflection;

namespace Backend.Models.Settings;

/// <summary>
/// a declared setting and its value
/// </summary>
[ReflectType]
public class SettingDetails {

    /// <summary>
    /// name of the setting
    /// </summary>
    public string Name { get; set; }

    /// <summary>
    /// what the setting does
    /// </summary>
    public string Description { get; set; }

    /// <summary>
    /// the value, absent when not set
    /// </summary>
    public object Value { get; set; }

    /// <summary>
    /// why the list shows no value although one is stored, absent otherwise
    /// </summary>
    public string Error { get; set; }
}
