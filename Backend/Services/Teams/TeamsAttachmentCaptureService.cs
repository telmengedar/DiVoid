using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Backend.Models.Messages;
using Backend.Models.Users;
using Backend.Services.Messages;
using Microsoft.Extensions.DependencyInjection;
using Pooshit.Http;
using Pooshit.Json;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Tokens;

namespace Backend.Services.Teams;

/// <summary>Durable bounded safe-GET capture with atomic complete-byte publication.</summary>
/// <param name="database">The private application database.</param>
/// <param name="options">The configured transport authority.</param>
/// <param name="inlineSources">The qualified native inline HTTP service.</param>
/// <param name="personalSources">The qualified personal-file HTTP service.</param>
/// <param name="logger">The bounded capture event logger.</param>
/// <param name="fileTokens">The isolated federated file-token provider.</param>
public sealed class TeamsAttachmentCaptureService(IEntityManager database, TeamsRoutingOptions options,
    [FromKeyedServices("TeamsAttachmentInline")] IHttpService inlineSources,
    [FromKeyedServices("TeamsAttachmentFile")] IHttpService personalSources, TeamsFileTokenService fileTokens, ILogger<TeamsAttachmentCaptureService> logger) {
    /// <summary>The initial local per-file byte bound.</summary>
    public const long MaxBytes = 100_000_000;

    /// <summary>The private chunk bound.</summary>
    public const int ChunkBytes = 1024 * 1024;

    static long Now => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    static string Text(object element, string property) => (element as Dictionary<string, object>)?.GetValueOrDefault(property) as string;

    /// <summary>Seeds descriptors in the same transaction as the private raw observation.</summary>
    /// <param name="database">The private application database.</param>
    /// <param name="messageId">The parent observation.</param>
    /// <param name="raw">The authenticated raw activity.</param>
    /// <param name="transaction">The observation transaction.</param>
    /// <returns>The descriptor persistence operation.</returns>
    internal static async Task SeedAsync(IEntityManager database, long messageId, byte[] raw, Transaction transaction, bool federated = false) {
        Dictionary<string, object> activity = Json.Read<Dictionary<string, object>>(new UTF8Encoding(false, true).GetString(raw));
        string service = Text(activity, "serviceUrl");
        string scope = Text(activity.GetValueOrDefault("conversation"), "conversationType");
        int slots = 0;
        if (activity.GetValueOrDefault("attachments") is IEnumerable<object> attachments) {
            int index = 0;
            foreach (object descriptor in attachments) {
                string contentType = Text(descriptor, "contentType");
                string locator = Text(descriptor, "contentUrl");
                string fetch = null;
                string reason = "non-file";
                string measuredType = "application/octet-stream";
                bool eligible = contentType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) == true || contentType == "application/vnd.microsoft.teams.file.download.info";
                if (locator?.StartsWith("data:", StringComparison.OrdinalIgnoreCase) == true) {
                    eligible = true;
                    int comma = locator.IndexOf(',');
                    if (comma > 5 && locator[..comma].EndsWith(";base64", StringComparison.OrdinalIgnoreCase)) {
                        measuredType = Mime(locator[5..(comma - 7)]);
                        locator = locator[(comma + 1)..];
                        fetch = "embedded";
                    } else reason = "unsupported-encoding";
                } else if (descriptor is Dictionary<string, object> fields && fields.GetValueOrDefault("content") is object embedded &&
                    Text(embedded, "encoding") == "base64" && Text(embedded, "data") is string base64) {
                    eligible = true;
                    fetch = "embedded";
                    locator = base64;
                    measuredType = Mime(contentType);
                } else if (contentType == "application/vnd.microsoft.teams.file.download.info") {
                    reason = "invalid-descriptor";
                    if (scope != "personal") reason = "unsupported-scope";
                    else if (Text((descriptor as Dictionary<string, object>)?.GetValueOrDefault("content"), "downloadUrl") is string download) {
                        locator = download;
                        if (!Uri.TryCreate(locator, UriKind.Absolute, out Uri uri) || !TeamsAttachmentNetwork.IsHttpsDns(uri) || !TeamsAttachmentNetwork.UnderHost(uri.IdnHost, "sharepoint.com")) reason = "unqualified-host";
                        else if (!HasTempauth(uri) && !federated) reason = "auth-unavailable";
                        else fetch = "personal";
                    }
                } else if (eligible) {
                    reason = "invalid-descriptor";
                    if (Uri.TryCreate(locator, UriKind.Absolute, out Uri uri) && Uri.TryCreate(service, UriKind.Absolute, out Uri serviceUri)) {
                        if (TeamsAttachmentNetwork.UnderService(uri, serviceUri) && Regex.IsMatch(uri.AbsolutePath, @"/v3/attachments/[A-Za-z0-9_.-]+/views/original$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) fetch = "inline";
                        else reason = "unqualified-host";
                    }
                }
                if (eligible && ++slots > 10) { fetch = null; reason = "count-limit"; }
                string name = SafeName(Text(descriptor, "name"), index);
                await database.Insert<TeamsAttachmentCapture>().Columns(row => row.Key, row => row.MessageId, row => row.NativeIndex,
                    row => row.FetchClass, row => row.Locator, row => row.ServiceUrl, row => row.State, row => row.Reason,
                    row => row.DownloadName, row => row.ContentType, row => row.DueAt)
                    .Values($"{messageId}:{index}", messageId, index, fetch, locator, service, fetch == null ? "unavailable" : "pending",
                        fetch == null ? reason : null, name, measuredType, Now).ExecuteAsync(transaction);
                index++;
            }
        }
        await database.Update<TeamsActivityObservation>().Set(row => row.AttachmentCapturesSeeded == true)
            .Where(row => row.MessageId == messageId).ExecuteAsync(transaction);
    }

    internal static string Mime(string value) => MediaTypeHeaderValue.TryParse(value, out MediaTypeHeaderValue type) && type.MediaType?.Contains('*') == false ? type.MediaType : "application/octet-stream";

    internal static string SafeName(string name, int index) {
        name = TeamsPublicText.PublicText(name ?? "", "/attachment/name", new List<TeamsContentOmission>());
        string safe = new string(name.Where(character => !char.IsControl(character) && character != '/' && character != '\\').Take(200).ToArray()).Trim();
        return safe is "" or "." or ".." ? $"attachment-{index}" : safe;
    }

    internal static bool HasTempauth(Uri uri) => uri.Query.TrimStart('?').Split('&').Any(part => {
        string[] pair = part.Split('=', 2);
        return Uri.UnescapeDataString(pair[0]).Equals("tempauth", StringComparison.OrdinalIgnoreCase) && pair.Length == 2 && !string.IsNullOrWhiteSpace(Uri.UnescapeDataString(pair[1]));
    });

    async Task<bool> EntitledAsync(long id, Transaction transaction = null) {
        TeamsActivityObservation parent = await database.Load<TeamsActivityObservation>().Where(row => row.MessageId == id).ExecuteEntityAsync(transaction);
        return options.Enabled && parent != null && parent.BotAppId == options.BotAppId &&
            Guid.TryParse(parent.TenantId, out Guid tenant) && tenant != Guid.Empty &&
            (options.AllowedTenantIds.Count == 0 || options.AllowedTenantIds.Contains(tenant)) &&
            (!parent.ExpiresAt.HasValue || parent.ExpiresAt > Now) &&
            await database.Load<User>(DB.Count()).Where(user => user.Id == parent.RecipientId && user.Enabled).ExecuteScalarAsync<long>(transaction) == 1;
    }

    /// <summary>Reconciles one bounded retained-observation batch without fabricating historical content.</summary>
    /// <param name="ct">The shutdown cancellation.</param>
    /// <returns>The bounded reconciliation operation.</returns>
    public async Task ReconcileAsync(CancellationToken ct) {
        await foreach (TeamsActivityObservation parent in database.Load<TeamsActivityObservation>().Where(row => !row.AttachmentCapturesSeeded).Limit(64).ExecuteEntitiesAsync()) {
            ct.ThrowIfCancellationRequested();
            await MessageService.Transact(database, async transaction => {
                long claimed = await database.Update<TeamsActivityObservation>().Set(row => row.AttachmentCapturesSeeded == true)
                    .Where(row => row.MessageId == parent.MessageId && !row.AttachmentCapturesSeeded).ExecuteAsync(transaction);
                if (claimed == 1 && parent.RawActivity != null) await SeedAsync(database, parent.MessageId, parent.RawActivity, transaction, options.FederatedTokenFile != null);
                return true;
            });
        }
    }

    /// <summary>Captures at most one due file; all IO is outside the claim transaction.</summary>
    /// <param name="ct">The shutdown cancellation.</param>
    /// <returns>Whether a due file was processed.</returns>
    public async Task<bool> CaptureNextAsync(CancellationToken ct) {
        long now = Now;
        TeamsAttachmentCapture row = await database.Load<TeamsAttachmentCapture>()
            .Where(item => (item.State == "pending" && item.DueAt <= now) || (item.State == "capturing" && item.LeaseUntil <= now))
            .OrderBy(item => item.MessageId, item => item.NativeIndex).Limit(1).ExecuteEntityAsync();
        if (row == null) return false;
        string priorAttempt = row.AttemptId;
        string attempt = Guid.NewGuid().ToString("N");
        bool claimed = await MessageService.Transact(database, async transaction => {
            if (!await EntitledAsync(row.MessageId, transaction) || row.Attempts >= 2) {
                string reason = row.Attempts >= 2 ? "timeout" : "authority-unavailable";
                long removed = await database.Update<TeamsAttachmentCapture>().Set(item => item.State == "unavailable", item => item.Reason == reason, item => item.Locator == null)
                    .Where(item => item.Key == row.Key && item.Attempts == row.Attempts &&
                        ((item.State == "pending" && item.DueAt <= now) || (item.State == "capturing" && item.LeaseUntil <= now))).ExecuteAsync(transaction);
                if (removed == 1) await DeleteAttempt(row, priorAttempt, transaction);
                return false;
            }
            long updated = await database.Update<TeamsAttachmentCapture>().Set(item => item.State == "capturing", item => item.AttemptId == attempt,
                item => item.Attempts == row.Attempts + 1, item => item.LeaseUntil == now + 115)
                .Where(item => item.Key == row.Key && item.Attempts == row.Attempts &&
                    ((item.State == "pending" && item.DueAt <= now) || (item.State == "capturing" && item.LeaseUntil <= now))).ExecuteAsync(transaction);
            if (updated == 1) await DeleteAttempt(row, priorAttempt, transaction);
            return updated == 1;
        });
        if (!claimed) return true;
        row.AttemptId = attempt;
        row.Attempts++;
        using CancellationTokenSource budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(100));
        string reason = null;
        bool retry = false;
        long due = Now + 1;
        try {
            if (row.FetchClass == "embedded") {
                byte[] embedded = Convert.FromBase64String(row.Locator);
                using MemoryStream stream = new(embedded, writable: false);
                await StoreAsync(row, stream, embedded.LongLength, row.ContentType, budget.Token);
            } else {
                using HttpResponseMessage response = await OpenAsync(row, budget.Token);
                row.SourceStatus = (int)response.StatusCode;
                if (response.StatusCode != HttpStatusCode.OK) {
                    reason = response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden ? "source-denied" : "source-error";
                    retry = row.SourceStatus == 429 || row.SourceStatus >= 500;
                    RetryConditionHeaderValue after = response.Headers.RetryAfter;
                    due = after?.Date?.ToUnixTimeSeconds() ?? (after?.Delta is TimeSpan delay ? Now + (long)Math.Ceiling(delay.TotalSeconds) : Now + 1);
                } else if (response.Content.Headers.ContentEncoding.Any(encoding => !encoding.Equals("identity", StringComparison.OrdinalIgnoreCase))) reason = "unsupported-encoding";
                else {
                    using Stream stream = await response.Content.ReadAsStreamAsync(budget.Token);
                    await StoreAsync(row, stream, response.Content.Headers.ContentLength, Mime(response.Content.Headers.ContentType?.ToString()), budget.Token);
                }
            }
        } catch (OperationCanceledException) { reason = "timeout"; retry = true; }
        catch (IOException) { reason = "transport-error"; retry = true; }
        catch (FormatException) { reason = "invalid-descriptor"; }
        catch (InvalidDataException error) { reason = error.Message; }
        catch (HttpRequestException error) { reason = error.Message == "unqualified-host" ? "unqualified-host" : "transport-error"; retry = reason == "transport-error"; }
        catch (Exception) { reason = "storage-error"; }
        if (reason != null) {
            string nextState = retry && row.Attempts < 2 ? "pending" : "unavailable";
            await MessageService.Transact(database, async transaction => {
                await DeleteAttempt(row, attempt, transaction);
                await database.Update<TeamsAttachmentCapture>().Set(item => item.State == nextState,
                    item => item.Reason == reason, item => item.SourceStatus == row.SourceStatus, item => item.DueAt == due)
                    .Where(item => item.Key == row.Key && item.State == "capturing" && item.AttemptId == attempt).ExecuteAsync(transaction);
                return true;
            });
        }
        return true;
    }

    Task<long> DeleteAttempt(TeamsAttachmentCapture row, string attempt, Transaction transaction = null) => database.Delete<TeamsAttachmentChunk>()
        .Where(chunk => chunk.MessageId == row.MessageId && chunk.NativeIndex == row.NativeIndex && chunk.AttemptId == attempt).ExecuteAsync(transaction);

    async Task<HttpResponseMessage> OpenAsync(TeamsAttachmentCapture row, CancellationToken ct) {
        if (!Uri.TryCreate(row.Locator, UriKind.Absolute, out Uri uri) || !TeamsAttachmentNetwork.IsHttpsDns(uri)) throw new InvalidDataException("unqualified-host");
        Uri service = row.FetchClass == "inline" ? new Uri(row.ServiceUrl) : null;
        string initialHost = uri.IdnHost;
        string bearer = null;
        string tenantSource = "none";
        string tenant = null;
        if (row.FetchClass == "personal" && options.FederatedTokenFile != null) {
            try {
                TeamsActivityObservation parent = await database.Load<TeamsActivityObservation>().Where(item => item.MessageId == row.MessageId).ExecuteEntityAsync();
                Dictionary<string, object> activity = Json.Read<Dictionary<string, object>>(new UTF8Encoding(false, true).GetString(parent.RawActivity));
                object descriptor = ((IEnumerable<object>)activity["attachments"]).ElementAt(row.NativeIndex);
                Dictionary<string, object> content = (descriptor as Dictionary<string, object>)?.GetValueOrDefault("content") as Dictionary<string, object>;
                tenantSource = content?.ContainsKey("tenantId") == true ? "descriptor" : "channel";
                tenant = content?.ContainsKey("tenantId") == true ? Text(content, "tenantId") :
                    Text((activity.GetValueOrDefault("channelData") as Dictionary<string, object>)?.GetValueOrDefault("tenant"), "id");
                bearer = await fileTokens.GetAsync(initialHost, tenant, ct);
            } catch (OperationCanceledException) { throw; }
            catch (Exception) {
                if (!HasTempauth(uri)) throw new InvalidDataException("auth-unavailable");
            }
        }
        if (row.FetchClass == "personal" && bearer == null && !HasTempauth(uri)) throw new InvalidDataException("auth-unavailable");
        IHttpService source = row.FetchClass == "inline" ? inlineSources : personalSources;
        for (int hop = 0; hop <= 21; hop++) {
            bool allowed = row.FetchClass == "inline" ? TeamsAttachmentNetwork.UnderService(uri, service) :
                (hop == 0 ? TeamsAttachmentNetwork.UnderHost(uri.IdnHost, "sharepoint.com") && (bearer != null || HasTempauth(uri)) :
                    uri.IdnHost.Equals(initialHost, StringComparison.OrdinalIgnoreCase) || bearer == null && new[] { "sharepoint.com", "sharepointonline.com", "files.1drv.com" }.Any(suffix => TeamsAttachmentNetwork.UnderHost(uri.IdnHost, suffix)));
            if (!allowed || !TeamsAttachmentNetwork.IsHttpsDns(uri)) throw new InvalidDataException(hop == 0 ? "unqualified-host" : "unqualified-redirect");
            using HttpRequestMessage request = new(HttpMethod.Get, uri);
            if (bearer != null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            using CancellationTokenSource headers = CancellationTokenSource.CreateLinkedTokenSource(ct);
            headers.CancelAfter(TimeSpan.FromSeconds(15));
            request.Options.Set(TeamsRequestCancellationHandler.Budget, headers.Token);
            HttpResponseMessage response;
            try {
                response = await source.Send<HttpResponseMessage>(request,
                    new HttpOptions { CompletionOption = HttpCompletionOption.ResponseHeadersRead, FollowRedirects = false });
            } catch (Exception error) when (row.FetchClass == "inline" && error is not HttpRequestException && error is not OperationCanceledException && error is not IOException) {
                throw new InvalidDataException("auth-unavailable");
            }
            row.SourceStatus = (int)response.StatusCode;
            if ((int)response.StatusCode < 300 || (int)response.StatusCode >= 400) {
                if (row.FetchClass == "personal" && response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) {
                    TeamsFileTokenProfile profile = TeamsFileTokenComparison.Read(request.Headers.Authorization?.Parameter, initialHost, tenant, options.BotAppId);
                    logger.LogWarning(new EventId(401, "TeamsPersonalFileSourceDenied"),
                        "TeamsPersonalFileSourceDenied messageId={MessageId} nativeIndex={NativeIndex} attemptId={AttemptId} attemptNumber={AttemptNumber} status={Status} bearerPresent={BearerPresent} tenantSource={TenantSource} redirectHop={RedirectHop} challenge={Challenge} spRequestGuid={SpRequestGuid} requestId={RequestId} xMsRequestId={XMsRequestId} tokenProfile={TokenProfile} audienceKind={AudienceKind} audienceResourceMatches={AudienceResourceMatches} audienceHostMatches={AudienceHostMatches} tokenTenantMatchesSelected={TokenTenantMatchesSelected} tokenClientMatchesBot={TokenClientMatchesBot} rolesPresent={RolesPresent}",
                        row.MessageId, row.NativeIndex, Guid.TryParseExact(row.AttemptId, "N", out Guid attemptId) ? attemptId.ToString("N") : null,
                        row.Attempts, (int)response.StatusCode,
                        request.Headers.Authorization?.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase) == true && !string.IsNullOrEmpty(request.Headers.Authorization.Parameter),
                        tenantSource, hop, TeamsFileFailureHeaders.Challenge(response.Headers),
                        TeamsFileFailureHeaders.Correlation(response.Headers, "SPRequestGuid"), TeamsFileFailureHeaders.Correlation(response.Headers, "request-id"),
                        TeamsFileFailureHeaders.Correlation(response.Headers, "x-ms-request-id"), profile.TokenProfile, profile.AudienceKind, profile.AudienceResourceMatches,
                        profile.AudienceHostMatches, profile.TokenTenantMatchesSelected, profile.TokenClientMatchesBot, profile.RolesPresent);
                }
                return response;
            }
            Uri location = response.Headers.Location;
            response.Dispose();
            if (hop == 21 || location == null || !Uri.TryCreate(uri, location, out Uri next)) throw new InvalidDataException("unqualified-redirect");
            uri = next;
        }
        throw new InvalidDataException("unqualified-redirect");
    }

    async Task StoreAsync(TeamsAttachmentCapture row, Stream source, long? declared, string type, CancellationToken ct) {
        (long size, string digest, int ordinal) = await TeamsPrivateChunkWriter.CopyAsync(source, MaxBytes, declared, null,
            (index, bytes, token) => WriteChunk(row, index, bytes, token), ct);
        ct.ThrowIfCancellationRequested();
        await MessageService.Transact(database, async transaction => {
            if (!await EntitledAsync(row.MessageId, transaction)) {
                await DeleteAttempt(row, row.AttemptId, transaction);
                await database.Update<TeamsAttachmentCapture>().Set(item => item.State == "unavailable", item => item.Reason == "authority-unavailable", item => item.Locator == null)
                    .Where(item => item.Key == row.Key && item.State == "capturing" && item.AttemptId == row.AttemptId).ExecuteAsync(transaction);
                return false;
            }
            ct.ThrowIfCancellationRequested();
            long changed = await database.Update<TeamsAttachmentCapture>().Set(item => item.State == "captured", item => item.Size == size,
                item => item.Sha256 == digest, item => item.ChunkCount == ordinal, item => item.ContentType == type,
                item => item.Reason == null, item => item.SourceStatus == row.SourceStatus, item => item.Locator == null)
                .Where(item => item.Key == row.Key && item.State == "capturing" && item.AttemptId == row.AttemptId && item.LeaseUntil > Now).ExecuteAsync(transaction);
            ct.ThrowIfCancellationRequested();
            if (changed != 1) await DeleteAttempt(row, row.AttemptId, transaction);
            return changed == 1;
        });
    }

    async Task WriteChunk(TeamsAttachmentCapture row, int ordinal, byte[] bytes, CancellationToken ct) {
        ct.ThrowIfCancellationRequested();
        await MessageService.Transact(database, async transaction => {
            long active = await database.Update<TeamsAttachmentCapture>().Set(item => item.LeaseUntil == item.LeaseUntil)
                .Where(item => item.Key == row.Key && item.State == "capturing" && item.AttemptId == row.AttemptId && item.LeaseUntil > Now).ExecuteAsync(transaction);
            if (active != 1 || !await EntitledAsync(row.MessageId, transaction)) throw new InvalidDataException("authority-unavailable");
            await database.Insert<TeamsAttachmentChunk>().Columns(chunk => chunk.Key, chunk => chunk.MessageId, chunk => chunk.NativeIndex, chunk => chunk.AttemptId, chunk => chunk.Ordinal, chunk => chunk.Bytes)
                .Values($"{row.Key}:{row.AttemptId}:{ordinal}", row.MessageId, row.NativeIndex, row.AttemptId, ordinal, bytes).ExecuteAsync(transaction);
            ct.ThrowIfCancellationRequested();
            return true;
        });
    }
}
