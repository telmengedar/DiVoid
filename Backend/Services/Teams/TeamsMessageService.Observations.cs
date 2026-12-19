using Backend.Extensions;
using Backend.Models.Messages;
using Backend.Models.Teams;
using Backend.Models.Users;
using Backend.Services.Messages;
using Microsoft.Teams.Apps;
using Microsoft.Teams.Apps.Schema;
using Microsoft.Teams.Apps.Schema.Entities;
using Microsoft.Teams.Core.Schema;
using Pooshit.AspNetCore.Services.Data;
using Pooshit.AspNetCore.Services.Formatters.DataStream;
using Pooshit.AspNetCore.Services.Errors.Exceptions;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Entities.Operations;
using Pooshit.Ocelot.Expressions;
using Pooshit.Ocelot.Fields;
using Pooshit.Ocelot.Entities.Operations.Prepared;
using Pooshit.Ocelot.Tokens;

namespace Backend.Services.Teams;

/// <summary>Persists authenticated Teams observations and exposes scoped public directories.</summary>
public sealed partial class TeamsMessageService {
    async Task<T> ObserveTransaction<T>(Func<Transaction, Task<T>> action, CancellationToken cancellationToken) {
        for (int attempt = 0; ; ++attempt) {
            cancellationToken.ThrowIfCancellationRequested();
            try {
                T result = await MessageService.Transact(database, action);
                TeamsAttachmentCaptureWorker.Wake();
                return result;
            } catch (Exception exception) when (attempt < 3 &&
                (exception is System.Data.DBConcurrencyException || IsUniqueViolation(exception))) {
            }
        }
    }

    static TeamsAccountMetadata Account(ChannelAccount account) {
        if (account == null)
            return null;
        TeamsChannelAccount native = TeamsChannelAccount.FromChannelAccount(account);
        return new TeamsAccountMetadata { Id = native.Id, AadObjectId = native.AadObjectId, Name = native.Name };
    }

    static TeamsMessageMetadata Metadata(TeamsActivity activity) {
        TeamsMessageMetadata result = new() {
            ActivityType = activity.Type,
            ConversationType = activity.Conversation?.ConversationType?.ToString(),
            ConversationId = activity.Conversation?.Id,
            ActivityId = activity.Id,
            TeamId = activity.ChannelData?.Team?.Id,
            TeamName = activity.ChannelData?.Team?.Name,
            ChannelId = activity.ChannelData?.Channel?.Id,
            ChannelName = activity.ChannelData?.Channel?.Name,
            From = Account(activity.From),
            Mentions = activity.Entities == null ? null : activity.GetMentions().Select(mention => {
                TeamsAccountMetadata account = Account(mention.Mentioned);
                return new TeamsMentionMetadata { Id = account?.Id, AadObjectId = account?.AadObjectId,
                    Name = account?.Name, Text = mention.Text };
            }).ToArray(),
            Attachments = (activity as MessageActivity)?.Attachments?.Select((attachment, index) => new TeamsAttachmentMetadata {
                Index = index, Availability = "not-captured", ContentType = attachment.ContentType, Name = attachment.Name
            }).ToArray()
        };
#pragma warning disable ExperimentalTeamsThreading
        if (result.ConversationType == "channel")
            result.ThreadRootActivityId = activity.ChannelData?.ReplyChain?.Id;
#pragma warning restore ExperimentalTeamsThreading
        return result;
    }

    /// <summary>Observes authenticated bot membership and supplied lifecycle labels without creating inbox messages.</summary>
    /// <param name="activity">The validated native lifecycle activity.</param>
    /// <param name="cancellationToken">The request cancellation.</param>
    /// <param name="rawActivity">The exact validated body for an inbox event observation.</param>
    /// <returns>The atomic observation operation.</returns>
    public Task ObserveLifecycleAsync(ConversationUpdateActivity activity, CancellationToken cancellationToken, byte[] rawActivity = null) =>
        ObserveTransaction(async transaction => {
            TeamsActivityObservation previous = rawActivity == null ? null : await database.Load<TeamsActivityObservation>()
                .Where(row => row.Key == ActivityKey(activity, rawActivity)).ExecuteEntityAsync(transaction);
            if (previous != null) {
                await SaveEvent(activity, rawActivity, previous.ProtocolStatus, previous.RecipientId, "teams", previous.TenantId, transaction);
                return true;
            }
            (long recipientId, string tag) = await binding.ResolveAsync(transaction, cancellationToken);
            string tenantId = Guid.Parse(activity.ChannelData.Tenant.Id).ToString("D");
            bool? installed = activity.MembersRemoved?.Any(member => member.Id == activity.Recipient.Id) == true ? false :
                activity.MembersAdded?.Any(member => member.Id == activity.Recipient.Id) == true ? true : null;
            TeamsMessageMetadata metadata = Metadata(activity);
            List<TeamsTarget> known = new();
            await foreach (TeamsTarget row in database.Load<TeamsTarget>()
                .Where(row => row.BotAppId == options.BotAppId && row.TenantId == tenantId).ExecuteEntitiesAsync(transaction))
                known.Add(row);
            foreach (TeamsTarget row in known) {
                bool team = metadata.TeamId != null && row.TeamId == metadata.TeamId;
                bool channel = metadata.ChannelId != null && row.ChannelId == metadata.ChannelId;
                bool conversation = metadata.ConversationId != null && row.ConversationId == metadata.ConversationId;
                bool changed = false;
                if (team && metadata.TeamName != null) { row.TeamName = metadata.TeamName; changed = true; }
                if (channel && metadata.ChannelName != null) { row.ChannelName = metadata.ChannelName; changed = true; }
                if (installed == false && (metadata.TeamId != null ? team : conversation))
                    changed |= Installation(row, activity, false);
                if (changed)
                    await SaveTarget(row, false, transaction);
            }
            if (!string.IsNullOrWhiteSpace(metadata.ConversationId))
                await ObserveTarget(activity, metadata, recipientId, tenantId, installed, transaction);
            if (rawActivity != null)
                await SaveEvent(activity, rawActivity, 200, recipientId, tag, tenantId, transaction);
            return true;
        }, cancellationToken);

    static bool Installation(TeamsTarget row, TeamsActivity activity, bool? installed) {
        if (!installed.HasValue)
            return false;
        DateTime observed = DateTimeOffset.TryParse(activity.Timestamp ?? activity.Properties.Get<string>("timestamp"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out DateTimeOffset timestamp) ? timestamp.UtcDateTime : DateTime.UtcNow;
        if (row.InstallationAt.HasValue && observed < row.InstallationAt.Value)
            return false;
        if (row.InstallationActivityId == activity.Id && row.Installed == installed)
            return false;
        row.Installed = installed;
        row.InstallationAt = observed;
        row.InstallationActivityId = activity.Id;
        return true;
    }

    async Task ObserveTarget(TeamsActivity activity, TeamsMessageMetadata metadata, long recipientId, string tenantId,
        bool? installed, Transaction transaction) {
        string key = Digest(options.BotAppId, tenantId, recipientId.ToString(System.Globalization.CultureInfo.InvariantCulture), metadata.ConversationId);
        TeamsTarget row = await database.Load<TeamsTarget>().Where(row => row.Key == key).ExecuteEntityAsync(transaction);
        bool insert = row == null;
        row ??= new TeamsTarget { Key = key, BotAppId = options.BotAppId, TenantId = tenantId,
            RecipientId = recipientId, ConversationId = metadata.ConversationId };
        if (row.BotAppId != options.BotAppId || row.TenantId != tenantId || row.RecipientId != recipientId || row.ConversationId != metadata.ConversationId)
            throw new InvalidOperationException("Teams target identity collision.");
        row.Type = metadata.ConversationType ?? row.Type;
        row.TeamId = metadata.TeamId ?? row.TeamId;
        row.TeamName = metadata.TeamName ?? row.TeamName;
        row.ChannelId = metadata.ChannelId ?? row.ChannelId;
        row.ChannelName = metadata.ChannelName ?? row.ChannelName;
        row.ServiceUrl = activity.ServiceUrl.OriginalString;
        row.BotId = activity.Recipient.Id;
        if (metadata.ConversationType == "personal")
            row.PersonalUserId = metadata.From?.Id ?? row.PersonalUserId;
        Installation(row, activity, installed);
        await SaveTarget(row, insert, transaction);
        DateTime now = DateTime.UtcNow;
        foreach (TeamsAccountMetadata account in new[] { metadata.From }.Concat(metadata.Mentions ?? []).Where(account => !string.IsNullOrWhiteSpace(account?.Id)))
            await ObservePerson(account, row, now, transaction);
    }

    async Task ObservePerson(TeamsAccountMetadata account, TeamsTarget target, DateTime now, Transaction transaction) {
        string key = Digest(target.BotAppId, target.TenantId, target.RecipientId.ToString(System.Globalization.CultureInfo.InvariantCulture), account.Id);
        TeamsPerson row = await database.Load<TeamsPerson>().Where(row => row.Key == key).ExecuteEntityAsync(transaction);
        bool insert = row == null;
        row ??= new TeamsPerson { Key = key, BotAppId = target.BotAppId, TenantId = target.TenantId,
            RecipientId = target.RecipientId, UserId = account.Id };
        if (row.BotAppId != target.BotAppId || row.TenantId != target.TenantId || row.RecipientId != target.RecipientId || row.UserId != account.Id)
            throw new InvalidOperationException("Teams person identity collision.");
        row.AadObjectId = account.AadObjectId ?? row.AadObjectId;
        row.DisplayName = account.Name ?? row.DisplayName;
        row.LastSeen = row.LastSeen > now ? row.LastSeen : now;
        row.SourceTargetKey = target.Key;
        await SavePerson(row, insert, transaction);
    }

    async Task SaveTarget(TeamsTarget value, bool insert, Transaction transaction) {
        long revision = value.Revision;
        value.Revision++;
        if (insert) {
            await database.Insert<TeamsTarget>()
                .Columns(row => row.Key, row => row.Revision, row => row.BotAppId, row => row.TenantId, row => row.RecipientId, row => row.ConversationId, row => row.Type, row => row.TeamId, row => row.TeamName, row => row.ChannelId, row => row.ChannelName, row => row.Installed, row => row.ServiceUrl, row => row.BotId, row => row.PersonalUserId, row => row.InstallationAt, row => row.InstallationActivityId)
                .Values(value.Key, value.Revision, value.BotAppId, value.TenantId, value.RecipientId, value.ConversationId, value.Type, value.TeamId, value.TeamName, value.ChannelId, value.ChannelName, value.Installed, value.ServiceUrl, value.BotId, value.PersonalUserId, value.InstallationAt, value.InstallationActivityId).ExecuteAsync(transaction);
        } else {
            long changed = await database.Update<TeamsTarget>()
                .Set(row => row.Revision == value.Revision, row => row.BotAppId == value.BotAppId, row => row.TenantId == value.TenantId, row => row.RecipientId == value.RecipientId, row => row.ConversationId == value.ConversationId, row => row.Type == value.Type, row => row.TeamId == value.TeamId, row => row.TeamName == value.TeamName, row => row.ChannelId == value.ChannelId, row => row.ChannelName == value.ChannelName, row => row.Installed == value.Installed, row => row.ServiceUrl == value.ServiceUrl, row => row.BotId == value.BotId, row => row.PersonalUserId == value.PersonalUserId, row => row.InstallationAt == value.InstallationAt, row => row.InstallationActivityId == value.InstallationActivityId)
                .Where(row => row.Key == value.Key && row.Revision == revision).ExecuteAsync(transaction);
            if (changed == 0)
                throw new System.Data.DBConcurrencyException();
        }
    }

    async Task SavePerson(TeamsPerson value, bool insert, Transaction transaction) {
        long revision = value.Revision;
        value.Revision++;
        if (insert) {
            await database.Insert<TeamsPerson>()
                .Columns(row => row.Key, row => row.Revision, row => row.BotAppId, row => row.TenantId, row => row.RecipientId, row => row.UserId, row => row.AadObjectId, row => row.DisplayName, row => row.LastSeen, row => row.SourceTargetKey)
                .Values(value.Key, value.Revision, value.BotAppId, value.TenantId, value.RecipientId, value.UserId, value.AadObjectId, value.DisplayName, value.LastSeen, value.SourceTargetKey).ExecuteAsync(transaction);
        } else {
            long changed = await database.Update<TeamsPerson>()
                .Set(row => row.Revision == value.Revision, row => row.BotAppId == value.BotAppId, row => row.TenantId == value.TenantId, row => row.RecipientId == value.RecipientId, row => row.UserId == value.UserId, row => row.AadObjectId == value.AadObjectId, row => row.DisplayName == value.DisplayName, row => row.LastSeen == value.LastSeen, row => row.SourceTargetKey == value.SourceTargetKey)
                .Where(row => row.Key == value.Key && row.Revision == revision).ExecuteAsync(transaction);
            if (changed == 0)
                throw new System.Data.DBConcurrencyException();
        }
    }

    async Task AuthorizeRegistry(long callerId) {
        if (callerId <= 0 || await database.Load<User>(DB.Count()).Where(user => user.Id == callerId && user.Enabled).ExecuteScalarAsync<long>() == 0)
            throw new NotFoundException<User>(callerId);
    }

    /// <summary>Lists only the caller's known targets for the current bot and allowed activity tenants.</summary>
    /// <param name="callerId">The enabled authenticated observation owner.</param>
    /// <param name="filter">Public projection and paging controls.</param>
    /// <param name="ct">Request cancellation.</param>
    /// <returns>The scoped standard page.</returns>
    public async Task<AsyncPageResponseWriter<TeamsTargetDetails>> ListTargets(long callerId, ListFilter filter, CancellationToken ct) {
        await AuthorizeRegistry(callerId);
        TeamsTargetMapper mapper = new();
        string[] tenants = options.AllowedTenantIds.Select(tenant => tenant.ToString("D")).ToArray();
        PredicateExpression<TeamsTarget> scope = new(row => row.RecipientId == callerId && row.BotAppId == options.BotAppId);
        if (!options.Enabled)
            scope &= new PredicateExpression<TeamsTarget>(row => row.RecipientId == 0);
        if (tenants.Length > 0)
            scope &= new PredicateExpression<TeamsTarget>(row => row.TenantId.In(tenants));
        return await RegistryPage(mapper.CreateOperation(database, filter.Fields).Where(scope.Content), mapper,
            new OrderByCriteria(DB.Property<TeamsTarget>(row => row.Key, "teamstarget"), true), filter, ct);
    }

    /// <summary>Lists only the caller's supplied people observations for the current bot and allowed tenants.</summary>
    /// <param name="callerId">The enabled authenticated observation owner.</param>
    /// <param name="filter">Public projection and paging controls.</param>
    /// <param name="ct">Request cancellation.</param>
    /// <returns>The scoped standard page.</returns>
    public async Task<AsyncPageResponseWriter<TeamsPersonDetails>> ListPeople(long callerId, ListFilter filter, CancellationToken ct) {
        await AuthorizeRegistry(callerId);
        TeamsPersonMapper mapper = new();
        string[] tenants = options.AllowedTenantIds.Select(tenant => tenant.ToString("D")).ToArray();
        PredicateExpression<TeamsPerson> scope = new(row => row.RecipientId == callerId && row.BotAppId == options.BotAppId);
        if (!options.Enabled)
            scope &= new PredicateExpression<TeamsPerson>(row => row.RecipientId == 0);
        if (tenants.Length > 0)
            scope &= new PredicateExpression<TeamsPerson>(row => row.TenantId.In(tenants));
        return await RegistryPage(mapper.CreateOperation(database, filter.Fields).Where(scope.Content), mapper,
            new OrderByCriteria(DB.Property<TeamsPerson>(row => row.Key, "teamsperson"), true), filter, ct);
    }

    /// <summary>Lists the Teams channel metadata of the caller's own inbox messages among the requested ids.</summary>
    /// <param name="callerId">The authenticated inbox recipient.</param>
    /// <param name="messageIds">The requested inbox message identifiers, at most one inbox page.</param>
    /// <param name="filter">Public fields, sort and paging controls.</param>
    /// <param name="ct">Request cancellation.</param>
    /// <returns>The recipient-scoped standard page.</returns>
    public Task<AsyncPageResponseWriter<TeamsInboxMessageDetails>> ListInboxMessages(long callerId, long[] messageIds, ListFilter filter, CancellationToken ct) {
        if (messageIds is not { Length: > 0 and <= 500 })
            throw new ArgumentException("Between 1 and 500 message ids are required.", nameof(messageIds));
        TeamsInboxMessageMapper mapper = new();
        return RegistryPage(mapper.CreateOperation(database, filter.Fields).Where(row => row.RecipientId == callerId && row.MessageId.In(messageIds)), mapper,
            new OrderByCriteria(DB.Property<TeamsInboxMessage>(row => row.MessageId, "teamsinboxmessage"), true), filter, ct);
    }

    async Task<AsyncPageResponseWriter<TDetails>> RegistryPage<TDetails, TEntity>(LoadOperation<TEntity> operation,
        FieldMapper<TDetails, TEntity> mapper, OrderByCriteria key, ListFilter filter, CancellationToken ct) {
        operation.ApplyFilter(filter, mapper);
        if (string.IsNullOrEmpty(filter.Sort))
            operation.OrderBy(key);
        else
            operation.OrderBy(new OrderByCriteria(mapper[filter.Sort].Field, !filter.Descending), key);
        WindowResult<TDetails, long> window = await mapper.WindowedFromOperation<long, TEntity>(operation, DB.CountOver(), ct, filter.Fields);
        return new AsyncPageResponseWriter<TDetails>(window.Items, () => window.WindowValue, filter.Continue);
    }
}
