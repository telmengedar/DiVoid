using System.Security.Claims;
using System.Threading.Tasks;
using Backend.Auth;
using Backend.Models.Settings;
using Backend.Services.Settings;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Pooshit.AspNetCore.Services.Data;

namespace Backend.Controllers.V1;

/// <summary>
/// lets admins change settings while the service runs
/// </summary>
[ApiController, Route("api/settings"), Authorize(Policy = "admin")]
[ProducesResponseType(401), ProducesResponseType(403)]
public class SettingController(ISettingStore settings) : ControllerBase {

    long? CallerId => long.TryParse(User.FindFirstValue(ClaimsExtensions.DivoidUserIdClaimType), out long id) ? id : null;

    /// <summary>
    /// lists every declared setting, set or not
    /// </summary>
    /// <returns>all settings</returns>
    [HttpGet, ProducesResponseType(200)]
    public async Task<Page<SettingDetails>> List() {
        SettingDetails[] result = await settings.List();
        return Page<SettingDetails>.Create(result, result.Length);
    }

    /// <summary>
    /// reads one setting
    /// </summary>
    /// <param name="name">name of the setting</param>
    /// <returns>the setting</returns>
    [HttpGet("{name}"), ProducesResponseType(200), ProducesResponseType(404)]
    public Task<SettingDetails> Get(string name) => settings.Get(name);

    /// <summary>
    /// replaces the value of a setting
    /// </summary>
    /// <param name="name">name of the setting</param>
    /// <param name="parameters">the new value</param>
    /// <returns>the setting with its new value</returns>
    [HttpPut("{name}"), ProducesResponseType(200), ProducesResponseType(400), ProducesResponseType(404)]
    public Task<SettingDetails> Set(string name, [FromBody] SettingParameters parameters) =>
        settings.Set(name, parameters.Value, CallerId);

    /// <summary>
    /// unsets a setting
    /// </summary>
    /// <param name="name">name of the setting</param>
    [HttpDelete("{name}"), ProducesResponseType(200), ProducesResponseType(404)]
    public Task Delete(string name) => settings.Delete(name, CallerId);
}
