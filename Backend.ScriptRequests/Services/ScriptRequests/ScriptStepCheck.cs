using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Backend.Models.ScriptRequests;

namespace Backend.Services.ScriptRequests;

/// <summary>Freezes the steps of a free change, refusing what the access does not allow.</summary>
public static class ScriptStepCheck {
    const int MaximumSteps = 50;
    const int MaximumLength = 20_000;
    static readonly string[] Methods = ["POST", "PUT", "PATCH", "DELETE"];
    static readonly string[] PatchNames = ["op", "path", "value"];
    static readonly Regex Address = new(@"^(/[A-Za-z0-9._-]+)+(\?[A-Za-z0-9._~!$&'()*+,;=:@/?\[\]-]*)?\z");

    /// <summary>Checks the steps against the access.</summary>
    /// <param name="steps">The steps as asked for.</param>
    /// <param name="access">The access they use.</param>
    /// <returns>The steps to freeze.</returns>
    public static ScriptStep[] Freeze(ScriptStepParameters[] steps, ScriptAccess access) {
        if (steps is not { Length: >= 1 and <= MaximumSteps } || steps.Any(step => step == null))
            throw new ArgumentException($"A free change has 1 to {MaximumSteps} steps");
        if (steps.Sum(Length) > MaximumLength)
            throw new ArgumentException($"The steps must not exceed {MaximumLength} characters together");

        HashSet<string> written = new(StringComparer.OrdinalIgnoreCase);
        ScriptStep[] frozen = new ScriptStep[steps.Length];
        for (int i = 0; i < steps.Length; i++) {
            ScriptStepParameters step = steps[i];
            frozen[i] = step.Field == null ? Call(step, access) : Change(step, access);
            IEnumerable<string> read = step.Field == null ? frozen[i].Conditions.Select(condition => condition.Path) : [step.Path];
            if (read.Any(path => written.Contains(PathOf(path))))
                throw new ArgumentException($"Step {i + 1} reads what an earlier step writes: send it as a second request after this one has run");
            written.Add(PathOf(step.Path));
        }

        return frozen;
    }

    static ScriptStep Call(ScriptStepParameters step, ScriptAccess access) {
        if (step.Old != null || step.New != null)
            throw new ArgumentException("A call has no old and new value: name a field to change one");
        if (!Methods.Contains(step.Method))
            throw new ArgumentException($"The method of a call is one of {string.Join(", ", Methods)}");

        ScriptAccessPath[] lines = Lines(access, step.Method, step.Path);
        if (lines.Any(line => line.ChangeField))
            throw new ArgumentException($"{step.Method} {step.Path} is only allowed as changing one field");

        JsonNode body = step.Body == null ? null : ScriptJson.Read(step.Body, "The body");
        string title = null;
        foreach (ScriptAccessPath line in lines)
            title = Limit(line, body) ?? title;

        ScriptCondition[] conditions = (step.Conditions ?? []).Select(condition => Condition(condition, step.Path, body, access)).ToArray();
        foreach (ScriptAccessPath line in lines.Where(line => line.PatchPaths != null))
            RequireOldValues(line, body, conditions);

        return new() {
            Form = "call",
            Method = step.Method,
            Path = step.Path,
            Title = title,
            Body = step.Body == null ? null : ScriptJson.Write(body),
            Conditions = conditions,
            KeepsWorking = lines.Any(line => line.KeepsWorking),
            Notes = Notes(lines)
        };
    }

    static ScriptStep Change(ScriptStepParameters step, ScriptAccess access) {
        if (step.Method != null || step.Body != null || step.Conditions != null)
            throw new ArgumentException("Changing one field takes a path, a field, an old and a new value only");
        if (step.New == null)
            throw new ArgumentException("Changing one field needs a new value");
        RequireNames(step.Field, 1);

        ScriptAccessPath[] lines = Lines(access, "PUT", step.Path);
        if (lines.Any(line => !line.ChangeField || line.ValueField != null || line.Require != null || line.NegativeField != null ||
                              line.PatchPaths != null))
            throw new ArgumentException($"Changing one field is not allowed on {step.Path}");
        Lines(access, "GET", step.Path);

        return new() {
            Form = "change",
            Method = "PUT",
            Path = step.Path,
            Field = step.Field,
            Old = step.Old == null ? null : ScriptJson.Write(ScriptJson.Read(step.Old, "The old value")),
            New = ScriptJson.Write(ScriptJson.Read(step.New, "The new value")),
            KeepsWorking = lines.Any(line => line.KeepsWorking),
            Notes = Notes(lines)
        };
    }

    static ScriptCondition Condition(ScriptConditionParameters condition, string callPath, JsonNode body, ScriptAccess access) {
        if (condition == null)
            throw new ArgumentException("A condition is empty");
        Lines(access, "GET", condition.Path);

        string[] field = condition.Field ?? [];
        string value = condition.Value;
        switch (condition.Expect) {
            case "value":
                if (value == null)
                    throw new ArgumentException("A condition expecting a value needs one");
                value = ScriptJson.Write(ScriptJson.Read(value, "The expected value"));
                break;
            case "count":
                if (value == null || !Regex.IsMatch(value, @"^[0-9]{1,6}\z"))
                    throw new ArgumentException("A condition expecting a count needs the number of entries");
                break;
            case "empty" or "missing":
                if (value != null)
                    throw new ArgumentException($"A condition expecting '{condition.Expect}' takes no value");
                break;
            default:
                throw new ArgumentException("A condition expects 'value', 'empty', 'missing' or 'count'");
        }

        RequireNames(field, condition.Expect == "count" ? 0 : 1);
        return new() {
            Path = condition.Path,
            Field = field,
            Expect = condition.Expect,
            Value = value,
            OldValue = condition.Expect != "count" && condition.Path == callPath && Writes(body, field)
        };
    }

    static bool Writes(JsonNode body, string[] field) {
        if (body is JsonArray operations)
            return operations.Any(operation => Replaces(operation) && Target(operation) is { } target && Leads(target, field));

        JsonNode current = body;
        foreach (string name in field)
            if (!ScriptFields.TryGetIgnoringCase(current, name, out current))
                return false;

        return true;
    }

    static bool Replaces(JsonNode operation) =>
        ScriptFields.TryGetIgnoringCase(operation, "op", out JsonNode op) && op?.GetValueKind() == JsonValueKind.String &&
        op.GetValue<string>().Equals("replace", StringComparison.OrdinalIgnoreCase);

    static string Target(JsonNode operation) =>
        ScriptFields.TryGetIgnoringCase(operation, "path", out JsonNode target) && target?.GetValueKind() == JsonValueKind.String
            ? target.GetValue<string>()
            : null;

    static bool Leads(string target, string[] field) => target.TrimStart('/').Split('/')
        .Select(segment => segment.Replace("~1", "/").Replace("~0", "~"))
        .SequenceEqual(field, StringComparer.OrdinalIgnoreCase);

    static void RequireOldValues(ScriptAccessPath line, JsonNode body, ScriptCondition[] conditions) {
        foreach (string target in body.AsArray().Select(Target))
            if (!conditions.Any(condition => condition.OldValue && Leads(target, condition.Field)))
                throw new ArgumentException(
                    $"{line.Method} {line.Path} needs a condition on the old value of {target}, read from the path of the call");
    }

    static string Limit(ScriptAccessPath line, JsonNode body) {
        foreach (string name in line.Require ?? [])
            if (!ScriptFields.TryGetIgnoringCase(body, name, out JsonNode required) || required == null ||
                required.GetValueKind() == JsonValueKind.String && string.IsNullOrWhiteSpace(required.GetValue<string>()))
                throw new ArgumentException($"{line.Method} {line.Path} needs '{name}' in the body");

        if (line.NegativeField != null && ScriptFields.TryGetIgnoringCase(body, line.NegativeField, out JsonNode number)) {
            if (number?.GetValueKind() != JsonValueKind.Number)
                throw new ArgumentException($"'{line.NegativeField}' has to be a number");
            if (ScriptJson.Write(number).StartsWith('-') &&
                !(ScriptFields.TryGetIgnoringCase(body, line.NegativeRequiresTrue, out JsonNode flag) && flag?.GetValueKind() == JsonValueKind.True))
                throw new ArgumentException($"A negative '{line.NegativeField}' needs '{line.NegativeRequiresTrue}': true");
        }

        if (line.PatchPaths != null && !(body is JsonArray { Count: > 0 } operations &&
                                         operations.All(operation => Patches(operation, line.PatchPaths)) &&
                                         operations.Select(Target).Distinct(StringComparer.OrdinalIgnoreCase).Count() == operations.Count))
            throw new ArgumentException(
                $"{line.Method} {line.Path} takes a JSON Patch list which replaces {string.Join(", ", line.PatchPaths)} only, each once with its new value");

        if (line.ValueField == null)
            return null;

        if (!ScriptFields.TryGetIgnoringCase(body, line.ValueField, out JsonNode named) || named?.GetValueKind() != JsonValueKind.String ||
            !line.Values.Contains(named.GetValue<string>()))
            throw new ArgumentException($"'{line.ValueField}' has to be one of {string.Join(", ", line.Values)}");

        return named.GetValue<string>();
    }

    static bool Patches(JsonNode operation, string[] allowed) =>
        operation is JsonObject entry && entry.All(pair => PatchNames.Contains(pair.Key, StringComparer.OrdinalIgnoreCase)) &&
        Replaces(entry) && ScriptFields.TryGetIgnoringCase(entry, "value", out _) &&
        allowed.Contains(Target(entry), StringComparer.OrdinalIgnoreCase);

    static ScriptAccessPath[] Lines(ScriptAccess access, string method, string path) {
        if (path == null || !Address.IsMatch(path) || PathOf(path).Split('/').Any(segment => segment is "." or ".."))
            throw new ArgumentException($"'{path}' is no allowed address: it begins with '/' and holds no '#', space, '%', '.' or '..' segment");

        string[] segments = PathOf(path).Split('/');
        ScriptAccessPath[] lines = access.Paths
            .Where(line => line.Method == method && Matches(line, segments, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        return lines.Any(line => Matches(line, segments, StringComparison.Ordinal))
            ? lines
            : throw new ArgumentException($"{method} {path} is not allowed by the access");
    }

    static bool Matches(ScriptAccessPath line, string[] segments, StringComparison comparison) =>
        line.Path?.Split('/') is { } pattern && pattern.Length == segments.Length &&
        pattern.Zip(segments).All(pair => pair.First == "*" || pair.First.Equals(pair.Second, comparison));

    static void RequireNames(string[] names, int minimum) {
        if (names.Length < minimum || names.Any(string.IsNullOrEmpty))
            throw new ArgumentException("A field is named by a list of names");
        foreach (string name in names)
            ScriptText.Require(name, "A field name");
    }

    static string[] Notes(ScriptAccessPath[] lines) => lines.Select(line => line.Note).Where(note => note != null).Distinct().ToArray();

    static string PathOf(string address) => address?.Split('?')[0];

    static int Length(ScriptStepParameters step) =>
        new[] { step.Method, step.Path, step.Body, step.Old, step.New }
            .Concat(step.Field ?? [])
            .Concat((step.Conditions ?? []).SelectMany(condition =>
                (condition?.Field ?? []).Append(condition?.Path).Append(condition?.Expect).Append(condition?.Value)))
            .Sum(text => text?.Length ?? 0);
}
