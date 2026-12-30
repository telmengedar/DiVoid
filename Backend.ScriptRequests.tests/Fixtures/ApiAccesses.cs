using Backend.Models.ScriptRequests;

namespace Backend.tests.Fixtures;

/// <summary>The access of the tests and the steps which use it.</summary>
public static class ApiAccesses {
    /// <summary>The note of the patchable account line.</summary>
    public const string RefillNote = "Switching autorefill on cannot be undone";

    /// <summary>An access to a stand-in with one line per kind of limit.</summary>
    /// <param name="api">The stand-in.</param>
    /// <returns>The access.</returns>
    public static ScriptAccess For(ApiStandIn api) => new() {
        Kind = "http", Description = "stand-in", Address = api.Address, TokenAddress = api.TokenAddress,
        ClientId = "client", ClientSecret = "client-secret-value", User = "operator", Password = "password-value",
        Paths = [
            Line("GET", "/v1/items/*"), Line("GET", "/v1/items"), Line("GET", "/v1/specs/*"), Line("GET", "/v1/accounts/*"),
            new() { Method = "PATCH", Path = "/v1/items/*", KeepsWorking = true },
            Line("POST", "/v1/items/*"), Line("POST", "/v1/items"), Line("PUT", "/v1/items/*"), Line("DELETE", "/v1/items/*"),
            new() { Method = "PUT", Path = "/v1/specs/*", ChangeField = true, KeepsWorking = true },
            new() { Method = "POST", Path = "/v1/tickets", ValueField = "topic", Values = ["pool.evaluate", "feed.import"] },
            new() {
                Method = "PATCH", Path = "/v1/accounts/*", PatchPaths = ["/monthlybudget", "/autorefill"],
                RequireOldValue = true, Note = RefillNote
            },
            new() {
                Method = "POST", Path = "/v1/accounts/transactions", Require = ["bookingKey"],
                NegativeField = "amount", NegativeRequiresTrue = "exact", Note = "Books money"
            }
        ]
    };

    /// <summary>The configuration of that access under a name.</summary>
    /// <param name="api">The stand-in.</param>
    /// <param name="name">The name of the access.</param>
    /// <returns>The settings.</returns>
    public static Dictionary<string, string?> Settings(ApiStandIn api, string name = "api") {
        ScriptAccess access = For(api);
        string root = $"Scripts:Access:{name}:";
        Dictionary<string, string?> settings = new() {
            [root + "Kind"] = access.Kind, [root + "Description"] = access.Description, [root + "Address"] = access.Address,
            [root + "TokenAddress"] = access.TokenAddress, [root + "ClientId"] = access.ClientId,
            [root + "ClientSecret"] = access.ClientSecret, [root + "User"] = access.User, [root + "Password"] = access.Password
        };
        for (int i = 0; i < access.Paths.Length; i++) {
            ScriptAccessPath line = access.Paths[i];
            string path = $"{root}Paths:{i}:";
            settings[path + "Method"] = line.Method;
            settings[path + "Path"] = line.Path;
            settings[path + "ChangeField"] = line.ChangeField.ToString();
            settings[path + "RequireOldValue"] = line.RequireOldValue.ToString();
            settings[path + "KeepsWorking"] = line.KeepsWorking.ToString();
            settings[path + "Note"] = line.Note;
            settings[path + "ValueField"] = line.ValueField;
            settings[path + "NegativeField"] = line.NegativeField;
            settings[path + "NegativeRequiresTrue"] = line.NegativeRequiresTrue;
            foreach ((string key, string[]? values) in new[] { ("Values", line.Values), ("Require", line.Require), ("PatchPaths", line.PatchPaths) })
                for (int entry = 0; entry < values?.Length; entry++)
                    settings[$"{path}{key}:{entry}"] = values[entry];
        }

        return settings.Where(setting => setting.Value != null).ToDictionary();
    }

    /// <summary>A call.</summary>
    /// <param name="method">The verb.</param>
    /// <param name="path">The path.</param>
    /// <param name="body">The body.</param>
    /// <param name="conditions">The conditions.</param>
    /// <returns>The step.</returns>
    public static ScriptStepParameters Call(string method, string path, string? body = null, params ScriptConditionParameters[] conditions) =>
        new() { Method = method, Path = path, Body = body, Conditions = conditions.Length == 0 ? null : conditions };

    /// <summary>Changing one field.</summary>
    /// <param name="path">The record.</param>
    /// <param name="old">The old value, null when missing.</param>
    /// <param name="value">The new value.</param>
    /// <param name="field">The names of the field.</param>
    /// <returns>The step.</returns>
    public static ScriptStepParameters Change(string path, string? old, string value, params string[] field) =>
        new() { Path = path, Field = field, Old = old, New = value };

    /// <summary>A condition.</summary>
    /// <param name="path">The read.</param>
    /// <param name="expect">The expectation.</param>
    /// <param name="value">The value or count.</param>
    /// <param name="field">The names of the field.</param>
    /// <returns>The condition.</returns>
    public static ScriptConditionParameters When(string path, string expect, string? value, params string[] field) =>
        new() { Path = path, Expect = expect, Value = value, Field = field };

    static ScriptAccessPath Line(string method, string path) => new() { Method = method, Path = path };
}
