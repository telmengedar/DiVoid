using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Backend.Services.ScriptRequests;

/// <summary>JSON which keeps every number as it is written.</summary>
public static class ScriptJson {
    static readonly JsonSerializerOptions Readable = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Reads a JSON text of a request, refusing doubled names and characters which can not be shown.</summary>
    /// <param name="text">The text.</param>
    /// <param name="what">What the text is, for the refusal.</param>
    /// <returns>The value, null for the JSON value null.</returns>
    public static JsonNode Read(string text, string what) {
        try {
            using JsonDocument document = JsonDocument.Parse(text);
            Check(document.RootElement, what);
            return JsonNode.Parse(text);
        } catch (JsonException) {
            throw new ArgumentException($"{what} is not JSON");
        } catch (InvalidOperationException) {
            throw new ArgumentException($"{what} holds half a surrogate pair");
        }
    }

    /// <summary>Reads an answer of another system, so that a later look at it can not fail.</summary>
    /// <param name="answer">The answer.</param>
    /// <returns>The value, null for the JSON value null.</returns>
    /// <exception cref="JsonException">The answer is not JSON.</exception>
    /// <exception cref="ArgumentException">A record names a property twice.</exception>
    /// <exception cref="InvalidOperationException">A text is no valid Unicode.</exception>
    public static JsonNode ReadAnswer(Stream answer) {
        JsonNode node = JsonNode.Parse(answer);
        Decode(node);
        return node;
    }

    static void Decode(JsonNode node) {
        switch (node) {
            case JsonObject record:
                foreach (KeyValuePair<string, JsonNode> pair in record)
                    Decode(pair.Value);
                break;
            case JsonArray list:
                foreach (JsonNode entry in list)
                    Decode(entry);
                break;
            case JsonValue value when value.GetValueKind() == JsonValueKind.String:
                value.GetValue<string>();
                break;
        }
    }

    /// <summary>Writes a value without white space.</summary>
    /// <param name="node">The value.</param>
    /// <returns>The JSON text.</returns>
    public static string Write(JsonNode node) => node?.ToJsonString(Readable) ?? "null";

    /// <summary>A text which is equal for two values written alike, whatever the order of their names.</summary>
    /// <param name="node">The value.</param>
    /// <returns>The text.</returns>
    public static string Written(JsonNode node) => node switch {
        JsonObject record => $"{{{string.Join(',', record.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => $"{Write(JsonValue.Create(pair.Key))}:{Written(pair.Value)}"))}}}",
        JsonArray list => $"[{string.Join(',', list.Select(Written))}]",
        _ => Write(node)
    };

    static void Check(JsonElement element, string what) {
        switch (element.ValueKind) {
            case JsonValueKind.Object:
                HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
                foreach (JsonProperty property in element.EnumerateObject()) {
                    ScriptText.RequirePlain(property.Name, what);
                    if (!names.Add(property.Name))
                        throw new ArgumentException($"{what} names '{property.Name}' twice");
                    Check(property.Value, what);
                }

                break;
            case JsonValueKind.Array:
                foreach (JsonElement entry in element.EnumerateArray())
                    Check(entry, what);
                break;
            case JsonValueKind.String:
                ScriptText.RequireProse(element.GetString(), what);
                break;
        }
    }
}
