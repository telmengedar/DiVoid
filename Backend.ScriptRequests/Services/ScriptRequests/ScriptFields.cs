using System.Text.Json.Nodes;

namespace Backend.Services.ScriptRequests;

/// <summary>Finds fields of JSON records by their names.</summary>
public static class ScriptFields {

    /// <summary>Looks for the field the names lead to.</summary>
    /// <param name="root">The value to start in.</param>
    /// <param name="names">The names, matched exactly.</param>
    /// <returns>Whether the answer is decided, whether the field is there, its value and the record holding it.
    /// It is not decided when a list or a value stands in the way, or a name only differs in case.</returns>
    public static (bool Decided, bool There, JsonNode Value, JsonObject Holder) Find(JsonNode root, IReadOnlyList<string> names) {
        JsonNode current = root;
        JsonObject holder = null;
        for (int i = 0; i < names.Count; i++) {
            if (current == null)
                return (true, false, null, null);
            if (current is not JsonObject record)
                return default;

            holder = record;
            if (!record.TryGetPropertyValue(names[i], out current))
                return record.Any(pair => pair.Key.Equals(names[i], StringComparison.OrdinalIgnoreCase))
                    ? default
                    : (true, false, null, i == names.Count - 1 ? holder : null);
        }

        return (true, true, current, holder);
    }

    /// <summary>Looks for a property of a record whatever the case of its name, as a server binding it would.</summary>
    /// <param name="body">The value.</param>
    /// <param name="name">The name.</param>
    /// <param name="value">The value of the property.</param>
    /// <returns>Whether the value is a record holding the property.</returns>
    public static bool TryGetIgnoringCase(JsonNode body, string name, out JsonNode value) {
        value = null;
        if (body is not JsonObject record)
            return false;

        KeyValuePair<string, JsonNode> found = record.FirstOrDefault(pair => pair.Key.Equals(name, StringComparison.OrdinalIgnoreCase));
        value = found.Value;
        return found.Key != null;
    }
}
