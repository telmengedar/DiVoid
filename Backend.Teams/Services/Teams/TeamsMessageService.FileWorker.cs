using System.Net;
using System.Net.Http.Headers;
using Backend.Models.Teams;
using Backend.Models.Messages;
using Microsoft.Teams.Apps;
using Microsoft.Teams.Apps.Schema;
using Microsoft.Teams.Core;
using Microsoft.Teams.Core.Http;
using Microsoft.Teams.Core.Schema;
using Pooshit.Json;
using Pooshit.Http;
using Pooshit.Ocelot.Clients;

namespace Backend.Services.Teams;

/// <summary>Processes only claimed native file stages; uncertain writes are never retried.</summary>
public sealed partial class TeamsMessageService {
    /// <summary>Runs one bounded outbound stage alongside the existing capture loop.</summary>
    /// <param name="ct">Host cancellation.</param>
    /// <returns>Whether one due stage was handled.</returns>
    internal async Task<bool> ProcessFileTransferAsync(CancellationToken ct) {
        await CleanupFileTransfers();
        long now = FileNow;
        TeamsFileTransfer row = await database.Load<TeamsFileTransfer>().Where(x =>
            x.Stage == "personal-pending" || x.Stage == "consent-pending" || x.Stage == "accepted-upload-pending" || x.Stage == "uploaded" ||
            ((x.Stage == "personal-sending" || x.Stage == "consent-sending" || x.Stage == "upload-sending" || x.Stage == "final-sending" || x.Stage == "staging") && x.LeaseUntil <= now))
            .Limit(1).ExecuteEntityAsync();
        if (row == null) return false;
        TeamsFileData data = FileState(row);
        string previous = row.Stage;
        if (previous.EndsWith("-sending", StringComparison.Ordinal) || previous == "staging") {
            data.ErrorStage = previous; data.ErrorCode = previous == "staging" ? "staging-interrupted" : "write-outcome-unknown";
            await SaveFileOutcome(row, data, previous == "staging" ? "failed" : "unknown", previous);
            return true;
        }
        try { await FileEligible(row, data); }
        catch (Exception exception) when (exception is Backend.Errors.Exceptions.MessageReplyException || exception is Pooshit.AspNetCore.Services.Errors.Exceptions.NotFoundException<Message>) {
            data.ErrorStage = previous; data.ErrorCode = "authority-unavailable";
            await SaveFileOutcome(row, data, row.ExpiresAt <= now ? "expired" : "failed", previous);
            return true;
        }
        string claimed = previous == "personal-pending" ? "personal-sending" : previous == "consent-pending" ? "consent-sending" : previous == "uploaded" ? "final-sending" : "upload-sending";
        row.LeaseUntil = now + 115;
        try { await SaveFileOutcome(row, data, claimed, previous); }
        catch (Backend.Errors.Exceptions.MessageReplyException) { return true; }
        TeamsSendObservation observation = new();
        TeamsSendObservation ambient = TeamsSendObservation.Current.Value;
        if (claimed != "upload-sending") TeamsSendObservation.Current.Value = observation;
        try {
            if (claimed == "upload-sending") {
                await UploadFile(row, data, ct);
                data.UploadConfirmed = true;
                await SaveFileOutcome(row, data, "uploaded", claimed);
            } else {
                using CancellationTokenSource budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
                budget.CancelAfter(TimeSpan.FromSeconds(15));
                await FileEligible(row, data);
                if (claimed == "personal-sending") {
                    CreateConversationResponse created = await connector.CreateConversationAsync(new ConversationParameters {
                        IsGroup = false, Bot = new ChannelAccount { Id = data.Route.BotId },
                        Members = [new ChannelAccount { Id = data.ActorId }], TenantId = data.Route.TenantId
                    }, new Uri(data.Route.ServiceUrl), requestContext: new BotRequestContext { BotAppId = options.BotAppId }, cancellationToken: budget.Token);
                    if (string.IsNullOrWhiteSpace(created?.Id)) throw new IOException("Personal creation confirmation is missing.");
                    await SavePersonalConversation(data.Route, created.Id);
                    await SaveFileOutcome(row, data, "consent-pending", claimed);
                    return true;
                }
                MessageActivityInput payload = NativeFilePayload(data, claimed == "consent-sending");
                if (claimed == "consent-sending" && Digest(payload.ToJson()) != data.ConsentPayloadHash)
                    throw new InvalidOperationException("Consent payload mismatch.");
                SendActivityResponse sent = await connector.SendActivityAsync(data.Route.NativeConversationId, payload, new Uri(data.Route.ServiceUrl),
                    requestContext: new BotRequestContext { BotAppId = options.BotAppId }, cancellationToken: budget.Token);
                if (string.IsNullOrWhiteSpace(sent?.Id)) throw new IOException("Native file confirmation is missing.");
                if (claimed == "consent-sending") {
                    TeamsFileTransfer latest = await LoadFile(row.CallerId, row.MessageId, Guid.Parse(row.OperationId));
                    if (latest.Stage != claimed || latest.AttemptId != row.AttemptId) throw new IOException("File claim changed.");
                    data.EarlyCallback = FileState(latest).EarlyCallback;
                    row = latest;
                    data.ConsentCardActivityId = sent.Id;
                    await SaveFileOutcome(row, data, "awaiting-consent", claimed);
                    if (data.EarlyCallback != null) await ApplyFileConsent(row, data, ActivityFields(Convert.FromBase64String(data.EarlyCallback)));
                } else {
                    data.FinalActivityId = sent.Id;
                    await SaveFileOutcome(row, data, "completed", claimed);
                    await DeleteFileChunks(row);
                    await ClearFileCapabilities(row, data);
                }
            }
        } catch (Exception exception) {
            Exception[] causes = FailureCauses(exception).ToArray();
            int? status = causes.OfType<HttpRequestException>().Where(cause => cause.StatusCode.HasValue)
                .Select(cause => (int?)cause.StatusCode.Value).FirstOrDefault();
            if (causes.Any(QuotesInput))
                logger.LogWarning("Teams file native stage failed operation={Operation} stage={Stage} httpStatus={HttpStatus} teamsStatus={TeamsStatus} teamsCode={TeamsCode} details={Details}",
                    row.OperationId, claimed, status, observation.Status, observation.Code, string.Join("\n", causes.Select(MessageFreeStack)));
            else logger.LogWarning(exception, "Teams file native stage failed operation={Operation} stage={Stage} httpStatus={HttpStatus} teamsStatus={TeamsStatus} teamsCode={TeamsCode}",
                row.OperationId, claimed, status, observation.Status, observation.Code);
            TeamsFileTransfer latest = await LoadFile(row.CallerId, row.MessageId, Guid.Parse(row.OperationId));
            if (latest?.Stage == claimed) {
                TeamsFileData saved = FileState(latest);
                saved.ErrorStage = claimed;
                saved.ErrorCode = "write-outcome-unknown";
                await SaveFileOutcome(latest, saved, "unknown", claimed);
            }
        } finally {
            TeamsSendObservation.Current.Value = ambient;
        }
        return true;
    }

    static MessageActivityInput NativeFilePayload(TeamsFileData data, bool consent) {
        MessageActivityInput payload = new() { Recipient = new ChannelAccount { Id = data.ActorId } };
        payload.Properties["from"] = new ChannelAccount { Id = data.Route.BotId };
        object content;
        if (consent) {
            content = Json.Read<Dictionary<string, object>>(data.ConsentPayload);
        } else {
            Dictionary<string, object> fields = new() { ["uniqueId"] = data.UniqueId };
            if (!string.IsNullOrWhiteSpace(data.FileType)) fields["fileType"] = data.FileType;
            content = fields;
        }
        payload.Attachments = [new TeamsAttachment {
            ContentType = new AttachmentContentType(consent ? "application/vnd.microsoft.teams.card.file.consent" : "application/vnd.microsoft.teams.card.file.info"),
            Name = consent ? data.File.Name : data.ProviderName,
            ContentUrl = consent ? null : new Uri(data.ContentUrl),
            Content = NativeCard(content)
        }];
        ValidateFinalPayload(payload);
        return payload;
    }

    async Task UploadFile(TeamsFileTransfer row, TeamsFileData data, CancellationToken ct) {
        await FileEligible(row, data);
        if (!QualifiedFileUrl(data.UploadUrl, true)) throw new IOException("File upload authentication is unavailable.");
        using CancellationTokenSource budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(100));
        using Stream stream = new TeamsAttachmentReadStream(data.File.Size, data.Chunks, async ordinal => {
            string key = Digest(row.Key, row.AttemptId, ordinal.ToString());
            return (await database.Load<TeamsFileChunk>().Where(x => x.Key == key && x.OwnerKey == row.Key && x.AttemptId == row.AttemptId).ExecuteEntityAsync())?.Bytes;
        }, () => FileEligible(row, data));
        using HttpRequestMessage request = new(HttpMethod.Put, new Uri(data.UploadUrl, UriKind.Absolute));
        request.Content = new StreamContent(stream, 65536);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        request.Content.Headers.ContentLength = data.File.Size;
        request.Content.Headers.ContentRange = new ContentRangeHeaderValue(0, data.File.Size - 1, data.File.Size);
        request.Options.Set(TeamsRequestCancellationHandler.Budget, budget.Token);
        using HttpResponseMessage response = await fileUploads.Send<HttpResponseMessage>(request,
            new HttpOptions { CompletionOption = HttpCompletionOption.ResponseHeadersRead, FollowRedirects = false });
        if (response.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.Created))
            throw new HttpRequestException("File PUT did not confirm completion.", null, response.StatusCode);
    }

    static bool QualifiedFileUrl(string value, bool upload) {
        if (!Uri.TryCreate(value, UriKind.Absolute, out Uri uri) || !TeamsAttachmentNetwork.IsHttpsDns(uri) ||
            !TeamsAttachmentNetwork.UnderHost(uri.IdnHost, "sharepoint.com")) return false;
        return !upload || uri.Query.TrimStart('?').Split('&').Any(part => {
            string[] pair = part.Split('=', 2);
            return Uri.UnescapeDataString(pair[0]).Equals("tempauth", StringComparison.OrdinalIgnoreCase) && pair.Length == 2 &&
                !string.IsNullOrWhiteSpace(Uri.UnescapeDataString(pair[1]));
        });
    }

    async Task ClearFileCapabilities(TeamsFileTransfer row, TeamsFileData data) {
        data.UploadUrl = null; data.ContentUrl = null; data.EarlyCallback = null;
        data.ConsentPayload = null; data.Chunks = 0;
        await MoveFile(row, data, row.Stage, row.Stage);
    }

    async Task CleanupFileTransfers() {
        long now = FileNow;
        List<TeamsFileTransfer> rows = new();
        await foreach (TeamsFileTransfer row in database.Load<TeamsFileTransfer>().Where(x => x.ExpiresAt <= now && x.LeaseUntil != 0).Limit(64).ExecuteEntitiesAsync()) rows.Add(row);
        foreach (TeamsFileTransfer row in rows) {
            TeamsFileData data = FileState(row);
            string previous = row.Stage;
            string stage = previous is "completed" or "unknown" or "declined" or "failed" ? previous :
                previous.EndsWith("-sending", StringComparison.Ordinal) ? "unknown" : "expired";
            if (stage == "expired") { data.ErrorCode = "file-expired"; data.ErrorStage = previous; }
            data.Context = null; data.UploadUrl = null; data.ContentUrl = null; data.EarlyCallback = null; data.ConsentPayload = null; data.Chunks = 0;
            row.ContextHash = null; row.LeaseUntil = 0;
            await SaveFileOutcome(row, data, stage, previous);
            await DeleteFileChunks(row);
        }
    }
}
