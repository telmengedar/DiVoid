using Backend.Extensions;
using Backend.Models.Messages;
using Backend.Models.Teams;
using Backend.Models.Users;
using Backend.Services.Users;
using Microsoft.Teams.Apps.Schema;
using Microsoft.Teams.Apps;
using Pooshit.AspNetCore.Services.Data;
using Pooshit.AspNetCore.Services.Errors.Exceptions;
using Pooshit.AspNetCore.Services.Formatters.DataStream;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Entities.Operations;
using Pooshit.Ocelot.Entities.Operations.Prepared;
using Pooshit.Ocelot.Expressions;
using Pooshit.Ocelot.Fields;
using Pooshit.Ocelot.Tokens;

namespace Backend.Services.Teams;

/// <inheritdoc />
public sealed class TeamsDirectoryService : ITeamsDirectoryService {
    readonly IEntityManager database;
    readonly TeamsRoutingOptions options;
    readonly IUserService users;

    /// <summary>Creates the Teams directory.</summary>
    /// <param name="database">The application database.</param>
    /// <param name="options">The trusted bot configuration.</param>
    /// <param name="users">The core user checks.</param>
    public TeamsDirectoryService(IEntityManager database, TeamsRoutingOptions options, IUserService users) {
        this.database = database;
        this.options = options;
        this.users = users;
    }

    /// <inheritdoc />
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

    /// <inheritdoc />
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

    /// <inheritdoc />
    public Task<AsyncPageResponseWriter<TeamsInboxMessageDetails>> ListInboxMessages(long callerId, long[] messageIds, ListFilter filter, CancellationToken ct) {
        if (messageIds is not { Length: > 0 and <= 500 })
            throw new ArgumentException("Between 1 and 500 message ids are required.", nameof(messageIds));
        TeamsInboxMessageMapper mapper = new();
        return RegistryPage(mapper.CreateOperation(database, filter.Fields).Where(row => row.RecipientId == callerId && row.MessageId.In(messageIds)), mapper,
            new OrderByCriteria(DB.Property<TeamsInboxMessage>(row => row.MessageId, "teamsinboxmessage"), true), filter, ct);
    }

    /// <inheritdoc />
    public async Task ObserveMembershipAsync(ConversationUpdateActivity activity, TeamsMessageMetadata metadata, long recipientId, string tenantId, Transaction transaction) {
        bool? installed = activity.MembersRemoved?.Any(member => member.Id == activity.Recipient.Id) == true ? false :
            activity.MembersAdded?.Any(member => member.Id == activity.Recipient.Id) == true ? true : null;
        List<TeamsTarget> known = new();
        await foreach (TeamsTarget row in database.Load<TeamsTarget>()
            .Where(row => row.BotAppId == options.BotAppId && row.TenantId == tenantId).ExecuteEntitiesAsync(transaction))
            known.Add(row);
        foreach (TeamsTarget row in known) {
            bool team = metadata.TeamId != null && row.TeamId == metadata.TeamId;
            bool channel = metadata.ChannelId != null && row.ChannelId == metadata.ChannelId;
            bool conversation = metadata.ConversationId != null && row.ConversationId == metadata.ConversationId;
            bool changed = false;
            if (team && metadata.TeamName != null) {
                row.TeamName = metadata.TeamName;
                changed = true;
            }
            if (channel && metadata.ChannelName != null) {
                row.ChannelName = metadata.ChannelName;
                changed = true;
            }
            if (installed == false && (metadata.TeamId != null ? team : conversation))
                changed |= Installation(row, activity, false);
            if (changed)
                await SaveTarget(row, false, transaction);
        }
        if (!string.IsNullOrWhiteSpace(metadata.ConversationId))
            await ObserveTarget(activity, metadata, recipientId, tenantId, installed, transaction);
    }

    /// <inheritdoc />
    public async Task ObserveTarget(TeamsActivity activity, TeamsMessageMetadata metadata, long recipientId, string tenantId,
        bool? installed, Transaction transaction) {
        string key = TeamsPersistence.Digest(options.BotAppId, tenantId, recipientId.ToString(System.Globalization.CultureInfo.InvariantCulture), metadata.ConversationId);
        TeamsTarget row = await database.Load<TeamsTarget>().Where(row => row.Key == key).ExecuteEntityAsync(transaction);
        bool insert = row == null;
        row ??= new TeamsTarget {
            Key = key,
            BotAppId = options.BotAppId,
            TenantId = tenantId,
            RecipientId = recipientId,
            ConversationId = metadata.ConversationId
        };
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

    /// <inheritdoc />
    public async Task<string> SavePersonalTargetAsync(TeamsSend route, string conversationId, Transaction transaction) {
        string key = TeamsPersistence.Digest(route.BotAppId, route.TenantId, route.CallerId.ToString(System.Globalization.CultureInfo.InvariantCulture), conversationId);
        TeamsTarget target = await database.Load<TeamsTarget>().Where(target => target.Key == key).ExecuteEntityAsync(transaction);
        bool insert = target == null;
        target ??= new TeamsTarget {
            Key = key,
            BotAppId = route.BotAppId,
            TenantId = route.TenantId,
            RecipientId = route.CallerId,
            ConversationId = conversationId,
            Type = "personal",
            PersonalUserId = route.UserId,
            ServiceUrl = route.ServiceUrl,
            BotId = route.BotId,
            Installed = true
        };
        if (!Qualified(target, route.CallerId) || target.ConversationId != conversationId || target.PersonalUserId != route.UserId)
            throw new InvalidOperationException("The confirmed personal target identity does not match the saved claim.");
        await SaveTarget(target, insert, transaction);
        return key;
    }

    /// <inheritdoc />
    public bool Qualified(TeamsTarget target, long callerId) => target != null && target.RecipientId == callerId && target.BotAppId == options.BotAppId &&
        Guid.TryParse(target.TenantId, out Guid tenant) && (options.AllowedTenantIds.Count == 0 || options.AllowedTenantIds.Contains(tenant));

    async Task AuthorizeRegistry(long callerId) {
        if (callerId <= 0 || !await users.IsEnabled(callerId))
            throw new NotFoundException<User>(callerId);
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

    async Task ObservePerson(TeamsAccountMetadata account, TeamsTarget target, DateTime now, Transaction transaction) {
        string key = TeamsPersistence.Digest(target.BotAppId, target.TenantId, target.RecipientId.ToString(System.Globalization.CultureInfo.InvariantCulture), account.Id);
        TeamsPerson row = await database.Load<TeamsPerson>().Where(row => row.Key == key).ExecuteEntityAsync(transaction);
        bool insert = row == null;
        row ??= new TeamsPerson {
            Key = key,
            BotAppId = target.BotAppId,
            TenantId = target.TenantId,
            RecipientId = target.RecipientId,
            UserId = account.Id
        };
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
}
