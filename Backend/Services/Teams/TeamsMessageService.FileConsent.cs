using System.Security.Cryptography;
using System.Text;
using Backend.Models.Teams;
using Microsoft.Teams.Apps;
using Microsoft.Teams.Apps.Schema;
using Pooshit.Json;
using Pooshit.Ocelot.Clients;

namespace Backend.Services.Teams;

/// <summary>Commits only the authenticated exact personal file-consent decision before acknowledgement.</summary>
public sealed partial class TeamsMessageService {
    /// <summary>Handles the single native consent invoke after the common signed envelope checks.</summary>
    /// <param name="activity">The already authenticated activity.</param>
    /// <param name="raw">The exact validated callback body.</param>
    /// <param name="ct">Request cancellation.</param>
    /// <returns>The committed safe protocol status.</returns>
    internal async Task<int> ReceiveFileConsentAsync(TeamsActivity activity, byte[] raw, CancellationToken ct) {
        Dictionary<string, object> fields = ActivityFields(raw);
        int status = 400;
        if (ValidFileConsentContext(raw) && fields.GetValueOrDefault("value") is Dictionary<string, object> value &&
            FileConsentProof(value.GetValueOrDefault("context")) is string context && value.GetValueOrDefault("action") as string is "accept" or "decline") {
            string hash = Digest(context);
            TeamsFileTransfer row = await database.Load<TeamsFileTransfer>().Where(x => x.ContextHash == hash).ExecuteEntityAsync();
            status = row == null ? 404 : await ApplyFileConsent(row, FileState(row), fields);
        }
        string outcome = status == 200 ? "file-consent-handled" : "file-consent-rejected";
        await ObserveActivityAsync(activity, raw, status, ct, outcome);
        if (status == 200) TeamsAttachmentCaptureWorker.Wake();
        return status;
    }

    async Task<int> ApplyFileConsent(TeamsFileTransfer row, TeamsFileData data, Dictionary<string, object> fields) {
        Dictionary<string, object> value = fields.GetValueOrDefault("value") as Dictionary<string, object>;
        string context = FileConsentProof(value?.GetValueOrDefault("context"));
        if (context == null || data.Context == null || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(context), Encoding.UTF8.GetBytes(data.Context))) return 403;
        Dictionary<string, object> from = fields.GetValueOrDefault("from") as Dictionary<string, object>;
        Dictionary<string, object> recipient = fields.GetValueOrDefault("recipient") as Dictionary<string, object>;
        Dictionary<string, object> conversation = fields.GetValueOrDefault("conversation") as Dictionary<string, object>;
        Dictionary<string, object> tenant = (fields.GetValueOrDefault("channelData") as Dictionary<string, object>)?.GetValueOrDefault("tenant") as Dictionary<string, object>;
        if (data.Route.BotAppId != options.BotAppId || from?.GetValueOrDefault("id") as string != data.ActorId ||
            recipient?.GetValueOrDefault("id") as string != data.Route.BotId ||
            conversation?.GetValueOrDefault("id") as string != data.Route.NativeConversationId || conversation?.GetValueOrDefault("conversationType") as string != "personal" ||
            !Guid.TryParse(tenant?.GetValueOrDefault("id") as string, out Guid tenantId) || tenantId.ToString("D") != data.Route.TenantId ||
            fields.GetValueOrDefault("serviceUrl") as string != data.Route.ServiceUrl ||
            (data.AadId != null && from?.GetValueOrDefault("aadObjectId") is string aad && aad != data.AadId)) return 403;
        string replyTo = fields.GetValueOrDefault("replyToId") as string;
        if (replyTo != null && data.ConsentCardActivityId != null && replyTo != data.ConsentCardActivityId) return 403;
        try { await FileEligible(row, data); }
        catch (Exception exception) when (exception is Backend.Errors.Exceptions.MessageReplyException || exception is Pooshit.AspNetCore.Services.Errors.Exceptions.NotFoundException<Backend.Models.Messages.Message>) { return 403; }
        string action = value.GetValueOrDefault("action") as string;
        if (action is not ("accept" or "decline")) return 400;
        if (row.Stage is not ("awaiting-consent" or "consent-sending")) return 200;
        Dictionary<string, object> upload = value.GetValueOrDefault("uploadInfo") as Dictionary<string, object>;
        if (action == "accept" && (upload == null || !QualifiedFileUrl(upload.GetValueOrDefault("uploadUrl") as string, true) ||
            !QualifiedFileUrl(upload.GetValueOrDefault("contentUrl") as string, false) || string.IsNullOrWhiteSpace(upload.GetValueOrDefault("uniqueId") as string))) return 400;
        if (row.Stage == "consent-sending") {
            if (data.EarlyCallback != null) return 200;
            data.EarlyCallback = Convert.ToBase64String(Encoding.UTF8.GetBytes(Json.WriteString(fields)));
            try { await MoveFile(row, data, row.Stage, row.Stage); }
            catch (Backend.Errors.Exceptions.MessageReplyException) {
                TeamsFileTransfer latest = await LoadFile(row.CallerId, row.MessageId, Guid.Parse(row.OperationId));
                return await ApplyFileConsent(latest, FileState(latest), fields);
            }
            return 200;
        }
        if (action == "accept") {
            data.UploadUrl = upload.GetValueOrDefault("uploadUrl") as string;
            data.ContentUrl = upload.GetValueOrDefault("contentUrl") as string;
            data.UniqueId = upload.GetValueOrDefault("uniqueId") as string;
            data.ProviderName = TeamsAttachmentCaptureService.SafeName(upload.GetValueOrDefault("name") as string ?? data.File.Name, 0);
            data.FileType = upload.GetValueOrDefault("fileType") as string;
            data.FileTenantId = upload.GetValueOrDefault("tenantId") as string;
        }
        data.EarlyCallback = null;
        try { await SaveFileOutcome(row, data, action == "accept" ? "accepted-upload-pending" : "declined", "awaiting-consent"); }
        catch (Backend.Errors.Exceptions.MessageReplyException) { return 200; }
        if (action == "decline") { await DeleteFileChunks(row); await ClearFileCapabilities(row, data); }
        return 200;
    }

    static string FileConsentProof(object context) {
        object proof = context is Dictionary<string, object> fields
            ? fields.Count == 1 ? fields.GetValueOrDefault("correlation") : null : context;
        return proof is string { Length: 43 } text ? text : null;
    }

    static bool ValidFileConsentContext(byte[] raw) {
        using System.Text.Json.JsonDocument document = System.Text.Json.JsonDocument.Parse(raw);
        System.Text.Json.JsonProperty[] values = document.RootElement.EnumerateObject().Where(field => field.Name == "value").ToArray();
        if (values.Length != 1 || values[0].Value.ValueKind != System.Text.Json.JsonValueKind.Object) return false;
        System.Text.Json.JsonProperty[] contexts = values[0].Value.EnumerateObject().Where(field => field.Name == "context").ToArray();
        if (contexts.Length != 1) return false;
        if (contexts[0].Value.ValueKind == System.Text.Json.JsonValueKind.String) return true;
        if (contexts[0].Value.ValueKind != System.Text.Json.JsonValueKind.Object) return false;
        System.Text.Json.JsonProperty[] properties = contexts[0].Value.EnumerateObject().ToArray();
        return properties.Length == 1 && properties[0].Name == "correlation" && properties[0].Value.ValueKind == System.Text.Json.JsonValueKind.String;
    }
}
