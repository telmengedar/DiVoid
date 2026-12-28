using System.Globalization;
using System.Text;
using Backend.Models.GoogleCloudAlerts;
using Pooshit.Json;

namespace Backend.Services.GoogleCloudAlerts;

/// <summary>Reads the needed fields of a webhook body of schema 1.2.</summary>
public static class GoogleCloudAlertReader {
    const int MaximumOpenings = 512;
    const int MaximumIdLength = 128;
    const int MaximumNameLength = 200;
    const int MaximumLabelLength = 100;
    const int MaximumLabels = 10;
    const int MaximumSeverityLength = 40;
    const int MaximumSummaryLength = 1000;
    const long LatestSecond = 253402300799;

    /// <summary>Reads an alert, ignoring every field which is not needed.</summary>
    /// <param name="body">The received bytes.</param>
    /// <param name="alert">The alert, null when the body is refused.</param>
    /// <param name="refusal">Why the body is refused, null when it is read.</param>
    /// <returns>Whether the body holds an alert.</returns>
    public static bool TryRead(byte[] body, out GoogleCloudAlert alert, out string refusal) {
        alert = null;
        // Pooshit.Json 0.3.40-preview recurses per level and overflows the stack without a depth limit (DiVoid #36370).
        if (body.Count(value => value is (byte)'{' or (byte)'[') > MaximumOpenings) {
            refusal = "too_many_brackets";
            return false;
        }

        Dictionary<string, object> request;
        try {
            request = Json.Read<Dictionary<string, object>>(new UTF8Encoding(false, true).GetString(body));
        } catch (Exception) {
            refusal = "unreadable";
            return false;
        }

        Dictionary<string, object> incident = Fields(request, "incident");
        if (incident == null) {
            refusal = "incident_missing";
            return false;
        }

        string id = Text(incident, "incident_id");
        if (id == null || id != Line(id, MaximumIdLength)) {
            refusal = "incident_id_invalid";
            return false;
        }

        string state = Text(incident, "state");
        bool closed = string.Equals(state, "closed", StringComparison.OrdinalIgnoreCase);
        if (!closed && !string.Equals(state, "open", StringComparison.OrdinalIgnoreCase)) {
            refusal = "state_invalid";
            return false;
        }

        refusal = null;
        alert = new() {
            IncidentId = id,
            Closed = closed,
            Test = string.Equals(Text(request, "version"), "test", StringComparison.OrdinalIgnoreCase),
            StartedAt = Seconds(incident, "started_at"),
            EndedAt = Seconds(incident, "ended_at"),
            Policy = Line(Text(incident, "policy_name"), MaximumNameLength),
            Condition = Line(Text(incident, "condition_name"), MaximumNameLength),
            Labels = Labels(incident, "resource").Concat(Labels(incident, "metric")).ToArray(),
            Severity = Line(Text(incident, "severity"), MaximumSeverityLength),
            Summary = Line(Text(incident, "summary"), MaximumSummaryLength),
            Url = Text(incident, "url")
        };
        return true;
    }

    /// <summary>Puts a value on one line without control or formatting characters and shortens it.</summary>
    /// <param name="value">The untrusted value.</param>
    /// <param name="maximumLength">Largest length of the result.</param>
    /// <returns>The line, null when nothing remains.</returns>
    public static string Line(string value, int maximumLength) {
        if (value == null)
            return null;
        StringBuilder line = new();
        foreach (Rune rune in value.EnumerateRunes()) {
            if (line.Length + rune.Utf16SequenceLength > maximumLength)
                break;
            bool hidden = Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format
                or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;
            line.Append(hidden ? " " : rune.ToString());
        }

        string result = line.ToString().Trim();
        return result.Length == 0 ? null : result;
    }

    static IEnumerable<string> Labels(Dictionary<string, object> incident, string group) =>
        (Fields(Fields(incident, group), "labels") ?? new())
            .Select(label => (Name: Line(label.Key, MaximumLabelLength), Value: Line(Scalar(label.Value), MaximumLabelLength)))
            .Where(label => label.Name != null && label.Value != null)
            .Take(MaximumLabels)
            .Select(label => $"{label.Name}={label.Value}");

    static Dictionary<string, object> Fields(Dictionary<string, object> source, string name) =>
        source?.GetValueOrDefault(name) as Dictionary<string, object>;

    static string Text(Dictionary<string, object> source, string name) => Scalar(source.GetValueOrDefault(name));

    static string Scalar(object value) => value switch {
        string text => text,
        long or double or bool => Convert.ToString(value, CultureInfo.InvariantCulture),
        _ => null
    };

    static long Seconds(Dictionary<string, object> source, string name) => source.GetValueOrDefault(name) switch {
        long seconds when seconds is > 0 and <= LatestSecond => seconds,
        double seconds when seconds is > 0 and <= LatestSecond => (long)seconds,
        _ => 0
    };
}
