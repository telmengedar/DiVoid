using System.Threading.Tasks;
using Backend.Models.Settings;
using Pooshit.Ocelot.Clients;

namespace Backend.Services.Settings;

/// <summary>
/// reads and writes the values of the declared <see cref="Setting"/>s
/// </summary>
public interface ISettingStore {

    /// <summary>
    /// reads the value of a setting for the feature which declared it
    /// </summary>
    /// <typeparam name="T">type of the value</typeparam>
    /// <param name="setting">the declared setting</param>
    /// <param name="transaction">transaction of the caller, if the value belongs to its work</param>
    /// <returns>the value, null when not set</returns>
    Task<T> Read<T>(Setting<T> setting, Transaction transaction = null) where T : class;

    /// <summary>
    /// whether a value is stored, readable or not
    /// </summary>
    /// <param name="name">name of the setting</param>
    /// <returns>true when a value is stored</returns>
    Task<bool> IsSet(string name);

    /// <summary>
    /// lists every declared setting with its value
    /// </summary>
    /// <returns>settings ordered by name</returns>
    Task<SettingDetails[]> List();

    /// <summary>
    /// reads one declared setting with its value
    /// </summary>
    /// <param name="name">name of the setting</param>
    /// <returns>the setting</returns>
    Task<SettingDetails> Get(string name);

    /// <summary>
    /// checks a value and replaces the stored one with it
    /// </summary>
    /// <param name="name">name of the setting</param>
    /// <param name="value">value as read from json without a target type</param>
    /// <param name="userId">acting user, null when nobody is signed in</param>
    /// <returns>the setting with its new value</returns>
    Task<SettingDetails> Set(string name, object value, long? userId);

    /// <summary>
    /// removes the stored value, if there is one
    /// </summary>
    /// <param name="name">name of the setting</param>
    /// <param name="userId">acting user, null when nobody is signed in</param>
    /// <returns>task to await</returns>
    Task Delete(string name, long? userId);
}
