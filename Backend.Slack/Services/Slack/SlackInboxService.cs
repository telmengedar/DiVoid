using Backend.Extensions;
using Backend.Models.Messages;
using Backend.Models.Slack;
using Backend.Services.Users;
using Pooshit.AspNetCore.Services.Data;
using Pooshit.AspNetCore.Services.Errors.Exceptions;
using Pooshit.AspNetCore.Services.Formatters.DataStream;
using Pooshit.Json;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Entities.Operations;
using Pooshit.Ocelot.Entities.Operations.Prepared;
using Pooshit.Ocelot.Fields;
using Pooshit.Ocelot.Tokens;

namespace Backend.Services.Slack;

/// <inheritdoc />
public sealed class SlackInboxService : ISlackInboxService {
    readonly IEntityManager database;
    readonly IUserService users;

    /// <summary>Creates the Slack inbox reads.</summary>
    /// <param name="database">The application database.</param>
    /// <param name="users">The core user checks.</param>
    public SlackInboxService(IEntityManager database, IUserService users) {
        this.database = database;
        this.users = users;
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
        SlackInbound row = await database.Load<SlackInbound>()
            .Where(row => row.MessageId == messageId && row.RecipientId == callerId).ExecuteEntityAsync();
        if (row == null || row.ExpiresAt <= DateTimeOffset.UtcNow.ToUnixTimeSeconds() || !await users.IsEnabled(callerId))
            throw new NotFoundException<Message>(messageId);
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
            Attachments = Json.Read<SlackEnvelope>(row.Payload).Event?.Files ?? [],
            Payload = Json.Read<Dictionary<string, object>>(row.Payload)
        };
    }
}
