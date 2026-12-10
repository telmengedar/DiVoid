using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Backend.Models.Teams;
using Pooshit.Json;

namespace Backend.Services.Teams;

/// <summary>Validates and hashes the closed first-adapter approval manifest.</summary>
public static class TeamsApprovalCodec {
    static readonly UTF8Encoding utf8 = new(false, true);
    internal static readonly string[] RegistrationFields = ["version", "approvalId", "effectId", "realmId", "taskId", "requestHash", "presentationHash", "intentHash", "codeHash", "profileHash", "adapterRevision", "targetBindingHash", "testBindingHash", "realTarget", "testTarget", "recordJson", "recordHash", "test", "approverBindingId", "approverBindingRevision", "expiresAt"];

    internal static Backend.Errors.Exceptions.MessageReplyException Error(HttpStatusCode status, string code) =>
        new(status, code, "The protected Teams approval request could not be accepted.");

    internal static Dictionary<string, object> Object(string text, string shape = "registration") {
        byte[] bytes = utf8.GetBytes(text);
        Utf8JsonReader reader = new(bytes, new JsonReaderOptions { MaxDepth = 16 });
        if (!reader.Read())
            throw new FormatException();
        ValidateObject(ref reader, shape);
        if (reader.Read())
            throw new FormatException();
        return Json.Read<Dictionary<string, object>>(text);
    }

    static void ValidateObject(ref Utf8JsonReader reader, string shape) {
        if (reader.TokenType != JsonTokenType.StartObject)
            throw new FormatException();
        string[] fields = shape switch {
            "registration" => RegistrationFields,
            "realTarget" => ["method", "url", "purpose"],
            "testTarget" => ["method", "url", "isolationLabel"],
            "test" => ["operationKey", "httpStatus", "result", "receiptJson", "receiptHash", "completedAt"],
            "record" => ["kind", "text"],
            "receipt" => ["operationKey", "recordHash", "receiptId", "status"],
            _ => throw new FormatException()
        };
        HashSet<string> seen = new(StringComparer.Ordinal);
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject) {
            if (reader.TokenType != JsonTokenType.PropertyName)
                throw new FormatException();
            string name = reader.GetString();
            if (!fields.Contains(name) || !seen.Add(name) || !reader.Read())
                throw new FormatException();
            if (shape == "registration" && name is "realTarget" or "testTarget" or "test")
                ValidateObject(ref reader, name);
            else if ((shape == "registration" && name is "version" or "expiresAt") ||
                     (shape == "test" && name is "httpStatus" or "completedAt")) {
                if (reader.TokenType != JsonTokenType.Number || !reader.TryGetInt64(out long number) || number < 0 ||
                    reader.ValueSpan.IsEmpty || (name == "version" && number != 1) ||
                    (name == "httpStatus" && number != 201))
                    throw new FormatException();
                foreach (byte value in reader.ValueSpan)
                    if (value < '0' || value > '9')
                        throw new FormatException();
            } else {
                if (reader.TokenType != JsonTokenType.String)
                    throw new FormatException();
                utf8.GetByteCount(reader.GetString());
            }
        }
        if (reader.TokenType != JsonTokenType.EndObject || seen.Count != fields.Length)
            throw new FormatException();
    }

    internal static void Keys(Dictionary<string, object> value, params string[] keys) {
        if (value == null || value.Count != keys.Length || keys.Any(key => !value.ContainsKey(key)))
            throw new FormatException();
    }

    internal static string Text(string value, int bytes) {
        if (string.IsNullOrWhiteSpace(value) || utf8.GetByteCount(value) > bytes)
            throw new FormatException();
        return value;
    }

    internal static void Hash(string value) {
        if (value == null || value.Length != 64 || value.Any(c => c is not (>= '0' and <= '9') and not (>= 'a' and <= 'f')))
            throw new FormatException();
    }

    internal static void Id(string value) {
        if (!Guid.TryParseExact(value, "D", out Guid id) || id == Guid.Empty || id.ToString("D") != value || value[14] != '4' || !"89ab".Contains(value[19]))
            throw new FormatException();
    }

    internal static void Url(string value) {
        Text(value, 2048);
        if (!Uri.TryCreate(value, UriKind.Absolute, out Uri uri) || uri.Scheme != "https" ||
            !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
            throw new FormatException();
    }

    /// <summary>Computes a lowercase SHA256 digest of exact UTF8 text bytes.</summary>
    /// <param name="text">The exact normalized text.</param>
    /// <returns>The lowercase hexadecimal digest.</returns>
    public static string TextHash(string text) => Convert.ToHexString(SHA256.HashData(utf8.GetBytes(text))).ToLowerInvariant();

    internal static string TupleHash(string domain, IEnumerable<string> values) {
        using MemoryStream stream = new();
        foreach (string value in new[] { domain }.Concat(values)) {
            byte[] bytes = utf8.GetBytes(value);
            byte[] length = new byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(length, checked((uint)bytes.Length));
            stream.Write(length);
            stream.Write(bytes);
        }
        return Convert.ToHexString(SHA256.HashData(stream.ToArray())).ToLowerInvariant();
    }

    internal static string[] Values(TeamsApprovalRegistration r) => [
        r.Version.ToString(CultureInfo.InvariantCulture), r.ApprovalId, r.EffectId, r.RealmId, r.TaskId,
        r.RequestHash, r.PresentationHash, r.IntentHash, r.CodeHash, r.ProfileHash, r.AdapterRevision,
        r.TargetBindingHash, r.TestBindingHash, r.RealTarget.Method, r.RealTarget.Url, r.RealTarget.Purpose,
        r.TestTarget.Method, r.TestTarget.Url, r.TestTarget.IsolationLabel, r.RecordJson, r.RecordHash,
        r.Test.OperationKey, r.Test.HttpStatus.ToString(CultureInfo.InvariantCulture), r.Test.Result,
        r.Test.ReceiptJson, r.Test.ReceiptHash, r.Test.CompletedAt.ToString(CultureInfo.InvariantCulture),
        r.ApproverBindingId, r.ApproverBindingRevision, r.ExpiresAt.ToString(CultureInfo.InvariantCulture)
    ];

    /// <summary>Computes the v1 length-prefixed complete registration digest.</summary>
    /// <param name="registration">The validated immutable manifest.</param>
    /// <returns>The complete registration hash.</returns>
    public static string RegistrationHash(TeamsApprovalRegistration registration) =>
        TupleHash("DiVoid/TeamsApprovalRegistration/v1", Values(registration));

    internal static TeamsApprovalRegistration Parse(string body, long now) {
        try {
            if (utf8.GetByteCount(body) > 24 * 1024)
                throw Error(HttpStatusCode.RequestEntityTooLarge, "approval_body_too_large");
            Dictionary<string, object> root = Object(body);
            Keys(root, RegistrationFields);
            Keys(root["realTarget"] as Dictionary<string, object>, "method", "url", "purpose");
            Keys(root["testTarget"] as Dictionary<string, object>, "method", "url", "isolationLabel");
            Keys(root["test"] as Dictionary<string, object>, "operationKey", "httpStatus", "result", "receiptJson", "receiptHash", "completedAt");
            TeamsApprovalRegistration r = Json.Read<TeamsApprovalRegistration>(body);
            if (r.Version != 1 || r.RealTarget.Method != "POST" || r.TestTarget.Method != "POST" ||
                r.Test.HttpStatus != 201 || r.Test.Result != "passed" || r.Test.CompletedAt > now ||
                r.Test.CompletedAt < 0 || r.ExpiresAt <= now || r.ExpiresAt > now + 300 ||
                r.Test.CompletedAt < r.ExpiresAt - 300)
                throw new FormatException();
            Id(r.ApprovalId); Id(r.EffectId);
            foreach (string value in new[] { r.RealmId, r.TaskId, r.AdapterRevision, r.ApproverBindingId, r.ApproverBindingRevision, r.Test.OperationKey })
                Text(value, 128);
            foreach (string value in new[] { r.RequestHash, r.PresentationHash, r.IntentHash, r.CodeHash, r.ProfileHash, r.TargetBindingHash, r.TestBindingHash, r.RecordHash, r.Test.ReceiptHash })
                Hash(value);
            Url(r.RealTarget.Url); Url(r.TestTarget.Url);
            Text(r.RealTarget.Purpose, 256); Text(r.TestTarget.IsolationLabel, 256);
            Text(r.RecordJson, 4096); Text(r.Test.ReceiptJson, 2048);
            if (TextHash(r.RecordJson) != r.RecordHash || TextHash(r.Test.ReceiptJson) != r.Test.ReceiptHash)
                throw new FormatException();
            Dictionary<string, object> record = Object(r.RecordJson, "record");
            Keys(record, "kind", "text");
            if (record["kind"] as string != "controlled-effect-check" || record["text"] is not string text)
                throw new FormatException();
            if (utf8.GetByteCount(text) > 2048)
                throw new FormatException();
            Dictionary<string, object> receipt = Object(r.Test.ReceiptJson, "receipt");
            Keys(receipt, "operationKey", "recordHash", "receiptId", "status");
            if (receipt["operationKey"] as string != r.Test.OperationKey || receipt["recordHash"] as string != r.RecordHash ||
                receipt["status"] as string != "appended" || receipt["receiptId"] is not string receiptId)
                throw new FormatException();
            Text(receiptId, 128);
            return r;
        } catch (Exception exception) when (exception is FormatException or ArgumentException or InvalidOperationException or InvalidCastException or OverflowException or System.Text.Json.JsonException) {
            throw Error(HttpStatusCode.BadRequest, "invalid-body");
        }
    }

    internal static Dictionary<string, object> Card(TeamsApprovalRegistration r) {
        string[] lines = ["Freigabe einer getesteten Aktion", "REAL: " + r.RealTarget.Url,
            "Zweck: " + r.RealTarget.Purpose, "ISOLIERTER TEST: " + r.TestTarget.Url,
            "Testisolation: " + r.TestTarget.IsolationLabel, "Exakter Datensatz: " + r.RecordJson,
            "Teststatus: passed / HTTP 201", "Testoperation: " + r.Test.OperationKey,
            "Vollständiger Testbeleg: " + r.Test.ReceiptJson, "Adapter: " + r.AdapterRevision,
            "Code: " + r.CodeHash, "Profil: " + r.ProfileHash, "Intent: " + r.IntentHash,
            "Testbindung: " + r.TestBindingHash, "Zielbindung: " + r.TargetBindingHash,
            "Datensatzhash: " + r.RecordHash, "Ablauf (UTC epoch): " + r.ExpiresAt.ToString(CultureInfo.InvariantCulture)];
        return new Dictionary<string, object> {
            ["type"] = "AdaptiveCard", ["version"] = "1.6",
            ["body"] = lines.Select(line => (object)new Dictionary<string, object> {
                ["type"] = "RichTextBlock", ["inlines"] = new object[] {
                    new Dictionary<string, object> { ["type"] = "TextRun", ["text"] = line }
                }
            }).ToArray(),
            ["actions"] = new[] { ("Ja, ausführen", "yes"), ("Nein", "no") }.Select(action => (object)new Dictionary<string, object> {
                ["type"] = "Action.Submit", ["title"] = action.Item1,
                ["data"] = new Dictionary<string, object> { ["q"] = r.ApprovalId, ["answer"] = action.Item2 }
            }).ToArray()
        };
    }
}
