using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using Backend.Errors.Exceptions;
using Backend.Extensions;
using Backend.Models.Messages;
using Backend.Models.Slack;
using Backend.Services.ReplyChannels;
using Backend.Services.Users;
using Microsoft.Net.Http.Headers;
using Pooshit.AspNetCore.Services.Data;
using Pooshit.AspNetCore.Services.Errors.Exceptions;
using Pooshit.AspNetCore.Services.Formatters.DataStream;
using Pooshit.Http;
using Pooshit.Http.Paths;
using Pooshit.Json;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Entities.Operations;
using Pooshit.Ocelot.Entities.Operations.Prepared;
using Pooshit.Ocelot.Fields;
using Pooshit.Ocelot.Tokens;

namespace Backend.Services.Slack;

/// <inheritdoc />
public sealed class SlackInboxService : ISlackInboxService {
    const int MentionCandidates = 10;
    static readonly TimeSpan LookupLimit = TimeSpan.FromSeconds(10);
    static readonly TimeSpan DownloadLimit = TimeSpan.FromSeconds(100);
    readonly IEntityManager database;
    readonly IUserService users;
    readonly ISlackWebApi api;
    readonly ILogger<SlackInboxService> logger;

    /// <summary>Creates the Slack inbox reads.</summary>
    /// <param name="database">The application database.</param>
    /// <param name="users">The core user checks.</param>
    /// <param name="api">The file lookups and downloads.</param>
    /// <param name="logger">The failure logger.</param>
    public SlackInboxService(IEntityManager database, IUserService users, ISlackWebApi api, ILogger<SlackInboxService> logger) {
        this.database = database;
        this.users = users;
        this.api = api;
        this.logger = logger;
    }

    /// <inheritdoc />
    public async Task<AsyncPageResponseWriter<SlackInboxMessageDetails>> ListAsync(long callerId, long[] messageIds, ListFilter filter, CancellationToken ct) {
        if (messageIds is not { Length: > 0 and <= 500 })
            throw new ArgumentException("Between 1 and 500 message ids are required.", nameof(messageIds));
        SlackInboxMessageMapper mapper = new();
        LoadOperation<SlackInbound> operation = mapper.CreateOperation(database, filter.Fields)
            .Where(row => row.RecipientId == callerId && row.MessageId.In(messageIds));
        OrderByCriteria key = new(DB.Property<SlackInbound>(row => row.MessageId, "slackinbound"), true);
        operation.ApplyFilter(filter, mapper);
        if (string.IsNullOrEmpty(filter.Sort))
            operation.OrderBy(key);
        else
            operation.OrderBy(new OrderByCriteria(mapper[filter.Sort].Field, !filter.Descending), key);
        WindowResult<SlackInboxMessageDetails, long> window = await mapper.WindowedFromOperation<long, SlackInbound>(operation, DB.CountOver(), ct, filter.Fields);
        return new AsyncPageResponseWriter<SlackInboxMessageDetails>(window.Items, () => window.WindowValue, filter.Continue);
    }

    /// <inheritdoc />
    public async Task<SlackActivityDetails> GetActivityAsync(long callerId, long messageId) {
        SlackInbound row = await Retained(callerId, messageId);
        using CancellationTokenSource limit = new(LookupLimit);
        return new SlackActivityDetails {
            MessageId = messageId,
            Untrusted = true,
            ExternalAuthorDisplayName = row.SenderName,
            Slack = new SlackMessageMetadata {
                Kind = row.Kind,
                Replyable = row.Replyable,
                ConversationId = row.ConversationId,
                ThreadTs = row.ThreadTs,
                SenderId = row.SenderId,
                SenderWorkspaceId = row.SenderWorkspaceId
            },
            ExpiresAt = row.ExpiresAt,
            Attachments = await AttachmentsOf(row, limit.Token),
            Payload = Json.Read<Dictionary<string, object>>(row.Payload)
        };
    }

    /// <inheritdoc />
    public async Task<SlackFileContent> OpenAttachmentAsync(long callerId, long messageId, int index, CancellationToken ct) {
        SlackInbound row = await Retained(callerId, messageId);
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(DownloadLimit);
        SlackFile[] attachments = await AttachmentsOf(row, limit.Token);
        if (index < 0 || index >= attachments.Length)
            throw Gone();
        SlackFileResponse answer = await api.GetAsync<SlackFileResponse>("files.info",
            new QueryParameters(new QueryParameter("file", attachments[index].Id)), limit.Token);
        if (answer?.Error is "file_not_found" or "file_deleted")
            throw Gone();
        if (answer is not { Ok: true, File: not null })
            throw Unavailable();
        SlackHostedFile file = answer.File;
        if (file.Size > FileStageEnvelope.MaxFileBytes)
            throw new MessageReplyException(HttpStatusCode.RequestEntityTooLarge, "file_too_large",
                $"DiVoid fetches files of at most {FileStageEnvelope.MaxFileBytes} bytes.");

        FileStream spool = null;
        try {
            using HttpResponseMessage response = file.IsExternal == true || file.Mode == "external"
                ? null : await api.DownloadAsync(file.UrlPrivateDownload ?? file.UrlPrivate, limit.Token);
            if (response == null)
                throw new MessageReplyException(HttpStatusCode.Conflict, "file_not_hosted",
                    "The bytes of this file are not kept by Slack; DiVoid does not fetch them.");
            if (!response.IsSuccessStatusCode) {
                logger.LogWarning("event=slack.download.status messageId={MessageId} status={Status}", messageId, (int)response.StatusCode);
                throw Unavailable();
            }
            spool = new FileStream(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()), FileMode.CreateNew, FileAccess.ReadWrite,
                FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
            string digest = await Spool(response, spool, file.Size, limit.Token);
            spool.Position = 0;
            SlackFileContent content = new(spool,
                MediaTypeHeaderValue.TryParse(file.Mimetype, out _) ? file.Mimetype : "application/octet-stream", file.Name, digest);
            spool = null;
            return content;
        } catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested) {
            logger.LogWarning("event=slack.download.failed messageId={MessageId} exception={Exception}", messageId, exception.GetType().Name);
            throw Unavailable();
        } finally {
            if (spool != null)
                await spool.DisposeAsync();
        }
    }

    async Task<SlackInbound> Retained(long callerId, long messageId) {
        SlackInbound row = await database.Load<SlackInbound>()
            .Where(row => row.MessageId == messageId && row.RecipientId == callerId).ExecuteEntityAsync();
        if (row == null || row.ExpiresAt <= DateTimeOffset.UtcNow.ToUnixTimeSeconds() || !await users.IsEnabled(callerId))
            throw new NotFoundException<Message>(messageId);
        return row;
    }

    async Task<SlackFile[]> AttachmentsOf(SlackInbound row, CancellationToken budget) {
        SlackEvent received = Json.Read<SlackEnvelope>(row.Payload).Event;
        if (received?.Files != null)
            return received.Files;
        return received?.Type == "app_mention" ? await MentionedFiles(received, budget) : [];
    }

    async Task<SlackFile[]> MentionedFiles(SlackEvent mention, CancellationToken budget) {
        long until = (long)decimal.Parse(mention.Ts, CultureInfo.InvariantCulture) + 1;
        SlackFileListResponse listed = await api.GetAsync<SlackFileListResponse>("files.list", new QueryParameters(
            new QueryParameter("channel", mention.Channel), new QueryParameter("user", mention.User),
            new QueryParameter("ts_to", until.ToString(CultureInfo.InvariantCulture)),
            new QueryParameter("count", MentionCandidates.ToString(CultureInfo.InvariantCulture))), budget);
        List<SlackHostedFile> shown = new();
        foreach (SlackHostedFile file in listed?.Files ?? []) {
            Dictionary<string, Dictionary<string, SlackShare[]>> shares = file.Shares ?? (await api.GetAsync<SlackFileResponse>(
                "files.info", new QueryParameters(new QueryParameter("file", file.Id)), budget))?.File?.Shares;
            if (shares?.Values.Any(kind => kind.GetValueOrDefault(mention.Channel)?.Any(share => share.Ts == mention.Ts) == true) == true)
                shown.Add(file);
        }
        return shown.OrderBy(file => file.Id, StringComparer.Ordinal)
            .Select(file => new SlackFile { Id = file.Id, Name = file.Name, Mimetype = file.Mimetype, Size = file.Size })
            .ToArray();
    }

    static async Task<string> Spool(HttpResponseMessage response, Stream spool, long? size, CancellationToken limit) {
        using IncrementalHash digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long count = 0;
        try {
            await using Stream body = await response.Content.ReadAsStreamAsync(limit);
            byte[] buffer = new byte[81920];
            int read;
            while ((read = await body.ReadAsync(buffer, limit)) != 0 && (count += read) <= size) {
                digest.AppendData(buffer, 0, read);
                await spool.WriteAsync(buffer.AsMemory(0, read), limit);
            }
        } catch (IOException) {
            throw Mismatch();
        }
        return count == size ? Convert.ToHexStringLower(digest.GetHashAndReset()) : throw Mismatch();
    }

    static MessageReplyException Gone() => new(HttpStatusCode.NotFound, "file_not_found", "This message has no such file, or Slack no longer holds it.");

    static MessageReplyException Unavailable() => new(HttpStatusCode.BadGateway, "file_unavailable", "Slack did not serve the file.");

    static MessageReplyException Mismatch() => new(HttpStatusCode.Conflict, "file_length_mismatch",
        "The received bytes do not have the length Slack reported.");
}
