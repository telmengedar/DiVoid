using Backend.Formatters;
using Pooshit.Reflection;

namespace Backend.Models.Settings;

/// <summary>
/// new value of a setting
/// </summary>
[ReflectType]
[AcceptedReadFields(typeof(SettingDetails))]
public class SettingParameters {

    /// <summary>
    /// the value, in the shape the setting is read in
    /// </summary>
    public object Value { get; set; }
}
