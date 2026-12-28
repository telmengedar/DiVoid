using System;
using System.Threading.Tasks;
using Backend.Models;
using Pooshit.Ocelot.Entities;

namespace Backend.Extensions;

/// <summary>
/// writes <see cref="Metadata"/> facts
/// </summary>
public static class MetadataExtensions {

    /// <summary>
    /// stores a fact, replacing a value already there
    /// </summary>
    /// <param name="database">access to database</param>
    /// <param name="name">name of the fact</param>
    /// <param name="value">new value</param>
    /// <returns>task to await</returns>
    public static async Task ReplaceMetadata(this IEntityManager database, string name, string value) {
        Task<long> Replace() => database.Update<Metadata>()
                                        .Set(m => m.Value == value)
                                        .Where(m => m.Name == name)
                                        .ExecuteAsync();

        if (await Replace() > 0)
            return;

        try {
            await database.Insert<Metadata>()
                          .Columns(m => m.Name, m => m.Value)
                          .Values(name, value)
                          .ExecuteAsync();
        } catch (Exception) {
            if (await Replace() == 0)
                throw;
        }
    }
}
