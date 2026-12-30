using System.Collections.Generic;
using System.Linq;

namespace Backend.Extensions;

/// <summary>
/// extensions for parsed json values
/// </summary>
public static class NullEntryExtensions {

    /// <summary>
    /// copies a json value without the object entries which hold null, at every depth
    /// </summary>
    /// <param name="value">parsed value of dictionaries, arrays and scalars</param>
    /// <returns>the copy, keeping the order of entries and the null elements of arrays</returns>
    public static object WithoutNullEntries(this object value) => value switch {
        Dictionary<string, object> fields => fields.WithoutNullEntries(),
        IEnumerable<object> items => items.Select(WithoutNullEntries).ToArray(),
        _ => value
    };

    /// <summary>
    /// copies a json object without the entries which hold null, at every depth
    /// </summary>
    /// <param name="fields">entries of the object</param>
    /// <returns>the copy, keeping the order of entries</returns>
    public static Dictionary<string, object> WithoutNullEntries(this Dictionary<string, object> fields) =>
        fields.Where(field => field.Value != null)
            .ToDictionary(field => field.Key, field => field.Value.WithoutNullEntries());
}
