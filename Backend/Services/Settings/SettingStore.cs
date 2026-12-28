using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Backend.Extensions;
using Backend.Models;
using Backend.Models.Settings;
using Microsoft.Extensions.Logging;
using Pooshit.AspNetCore.Services.Errors.Exceptions;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;

namespace Backend.Services.Settings;

/// <inheritdoc />
public class SettingStore(IEntityManager database, IEnumerable<Setting> settings, ILogger<SettingStore> logger) : ISettingStore {

    /// <inheritdoc />
    public async Task<T> Read<T>(Setting<T> setting, Transaction transaction = null) where T : class =>
        (T)await Value(setting, transaction);

    /// <inheritdoc />
    public async Task<bool> IsSet(string name) => await Row(name, null) != null;

    /// <inheritdoc />
    public async Task<SettingDetails[]> List() {
        List<SettingDetails> result = [];
        foreach (Setting setting in settings.OrderBy(s => s.Name, StringComparer.Ordinal)) {
            try {
                result.Add(Details(setting, await Value(setting, null)));
            } catch (InvalidDataException exception) {
                logger.LogError(exception, "event=setting.unreadable setting={Setting}", setting.Name);
                SettingDetails unreadable = Details(setting, null);
                unreadable.Error = exception.Message;
                result.Add(unreadable);
            }
        }

        return result.ToArray();
    }

    /// <inheritdoc />
    public async Task<SettingDetails> Get(string name) {
        Setting setting = Declared(name);
        return Details(setting, await Value(setting, null));
    }

    /// <inheritdoc />
    public async Task<SettingDetails> Set(string name, object value, long? userId) {
        Setting setting = Declared(name);
        string stored = await setting.Format(value);
        await database.ReplaceMetadata(setting.Name, stored);
        logger.LogInformation("event=setting.set setting={Setting} userId={UserId}", setting.Name, userId);
        return Details(setting, setting.Read(stored));
    }

    /// <inheritdoc />
    public async Task Delete(string name, long? userId) {
        Setting setting = Declared(name);
        string key = setting.Name;
        long removed = await database.Delete<Metadata>()
                                     .Where(m => m.Name == key)
                                     .ExecuteAsync();
        if (removed > 0)
            logger.LogInformation("event=setting.removed setting={Setting} userId={UserId}", key, userId);
    }

    static SettingDetails Details(Setting setting, object value) => new() {
        Name = setting.Name,
        Description = setting.Description,
        Value = value
    };

    Setting Declared(string name) =>
        settings.SingleOrDefault(s => s.Name == name)
        ?? throw new NotFoundException<SettingDetails>(name, $"There is no setting '{name}'");

    Task<Metadata> Row(string name, Transaction transaction) => database.Load<Metadata>()
                                                                        .Where(m => m.Name == name)
                                                                        .ExecuteEntityAsync(transaction);

    async Task<object> Value(Setting setting, Transaction transaction) {
        Metadata row = await Row(setting.Name, transaction);
        return row == null ? null : setting.Read(row.Value);
    }
}
