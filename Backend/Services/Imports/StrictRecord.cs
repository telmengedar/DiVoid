using System.Globalization;
using Pooshit.Json;

namespace Backend.Services.Imports;

/// <summary>
/// json object whose values are taken only if they have exactly the expected kind
/// </summary>
class StrictRecord {
    readonly Dictionary<string, object> values;

    StrictRecord(Dictionary<string, object> values) => this.values = values;

    /// <summary>
    /// reads a json object
    /// </summary>
    /// <param name="json">text of the object</param>
    /// <returns>the object</returns>
    /// <exception cref="ArgumentException">the text is no json object</exception>
    internal static StrictRecord Read(string json) {
        Dictionary<string, object> values;
        try {
            values = Json.Read<Dictionary<string, object>>(json);
        } catch (Exception) {
            throw new ArgumentException("no json object");
        }

        return new(values ?? throw new ArgumentException("no json object"));
    }

    /// <summary>
    /// refuses a missing or an additional field
    /// </summary>
    /// <param name="fields">the fields the object consists of</param>
    /// <returns>this object</returns>
    internal StrictRecord Exactly(params string[] fields) {
        string missing = fields.FirstOrDefault(f => !values.ContainsKey(f));
        if (missing != null)
            throw new ArgumentException($"field '{missing}' is missing");
        if (values.Count != fields.Length)
            throw new ArgumentException("unknown field");
        return this;
    }

    internal bool IsNull(string field) => Value(field) == null;

    internal long Number(string field) => Value(field) as long? ?? throw Wrong(field);

    internal long? NumberOrNull(string field) => IsNull(field) ? null : Number(field);

    internal double Decimal(string field) => Value(field) switch {
        double value => value,
        long value => value,
        _ => throw Wrong(field)
    };

    internal bool Flag(string field) => Value(field) as bool? ?? throw Wrong(field);

    internal string Text(string field) => Value(field) as string ?? throw Wrong(field);

    internal string TextOrNull(string field) => IsNull(field) ? null : Text(field);

    internal DateTime Time(string field) => DateTime.TryParseExact(Text(field), "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime time)
        ? DateTime.SpecifyKind(time, DateTimeKind.Utc)
        : throw Wrong(field);

    internal StrictRecord Object(string field) => Value(field) is Dictionary<string, object> nested ? new(nested) : throw Wrong(field);

    internal object[] Items(string field) => Value(field) as object[] ?? throw Wrong(field);

    internal static StrictRecord Of(object item) => item is Dictionary<string, object> values ? new(values) : throw new ArgumentException("no json object");

    object Value(string field) => values.TryGetValue(field, out object value) ? value : throw new ArgumentException($"field '{field}' is missing");

    static ArgumentException Wrong(string field) => new($"field '{field}' has a value of the wrong kind");
}
