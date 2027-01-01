using System;
using System.Threading;
using System.Threading.Tasks;
using Backend.Extensions;
using Backend.Errors.Exceptions;
using Backend.Models.Messages;
using Backend.Models.Users;
using Backend.Services.Transactions;
using Pooshit.AspNetCore.Services.Errors.Exceptions;
using Pooshit.AspNetCore.Services.Data;
using Pooshit.AspNetCore.Services.Formatters.DataStream;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Entities.Operations;
using Pooshit.Ocelot.Entities.Operations.Prepared;
using Pooshit.Ocelot.Expressions;
using Pooshit.Ocelot.Fields;
using Pooshit.Ocelot.Tokens;

namespace Backend.Services.Messages;

/// <inheritdoc />
public class MessageService : IMessageService {
    readonly IEntityManager database;
    readonly UnitOfWorkRunner units;

    /// <summary>
    /// creates a new <see cref="MessageService"/>
    /// </summary>
    /// <param name="database">access to database</param>
    /// <param name="units">runs writes and publishes the inbox changes they commit</param>
    public MessageService(IEntityManager database, UnitOfWorkRunner units) {
        this.database = database;
        this.units = units;
    }


    /// <inheritdoc />
    public Task<MessageDetails> Create(long callerId, MessageDetails details, CancellationToken ct = default) =>
        units.RunAsync(async work => {
            long id = await InsertAsync(database, callerId, details, work);
            return await ReadMessage(callerId, isAdmin: true, id, work.Transaction);
        }, serializable: false, ct);

    /// <inheritdoc />
    public Task<long> Insert(long callerId, MessageDetails details, UnitOfWork work) =>
        InsertAsync(database, callerId, details, work);

    internal static async Task<long> InsertAsync(IEntityManager database, long callerId, MessageDetails details, UnitOfWork work) {
        if (details.RecipientId is null or <= 0)
            throw new ArgumentException("RecipientId must be a valid user id", nameof(details));

        string subject = details.Subject?.Trim() ?? "";
        if (string.IsNullOrEmpty(subject))
            throw new ArgumentException("Subject must not be empty", nameof(details));
        if (subject.Length > 256)
            throw new ArgumentException("Subject must not exceed 256 characters", nameof(details));
        if (string.IsNullOrEmpty(details.Body))
            throw new ArgumentException("Body must not be empty", nameof(details));

        long recipientId = details.RecipientId.Value;
        long recipientExists = await database.Load<User>(DB.Count())
                                              .Where(u => u.Id == recipientId && u.Enabled)
                                              .ExecuteScalarAsync<long>(work.Transaction);
        if (recipientExists == 0)
            throw new NotFoundException<User>(recipientId);

        DateTime now = DateTime.UtcNow;
        long id = await database.Insert<Message>()
                                .Columns(m => m.AuthorId, m => m.RecipientId, m => m.Subject, m => m.Body, m => m.CreatedAt)
                                .Values(callerId, recipientId, subject, details.Body, now)
                                .ReturnID()
                                .ExecuteAsync(work.Transaction);
        work.RecordMessage(recipientId);
        return id;
    }


    /// <inheritdoc />
    public Task<MessageDetails> GetById(long callerId, bool isAdmin, long id) =>
        ReadMessage(callerId, isAdmin, id, null);

    async Task<MessageDetails> ReadMessage(long callerId, bool isAdmin, long id, Transaction transaction) {
        MessageMapper mapper = new();
        long scopedCallerId = callerId;
        LoadOperation<Message> operation = isAdmin
            ? mapper.CreateOperation(database).Where(m => m.Id == id)
            : mapper.CreateOperation(database).Where(m => m.Id == id && (m.AuthorId == scopedCallerId || m.RecipientId == scopedCallerId));

        using Reader reader = await operation.ExecuteReaderAsync(transaction);
        MessageDetails message = await mapper.EntityFromReader(reader);

        if (message == null)
            throw new NotFoundException<Message>(id);

        return message;
    }


    /// <inheritdoc />
    public async Task<AsyncPageResponseWriter<MessageDetails>> ListPaged(long callerId, bool isAdmin, MessageFilter filter = null, CancellationToken ct = default) {
        filter ??= new();

        MessageMapper mapper = new();
        PredicateExpression<Message> predicate = BuildPredicate(callerId, isAdmin, filter);

        LoadOperation<Message> operation = mapper.CreateOperation(database, filter.Fields);

        if (string.IsNullOrEmpty(filter.Sort)) {
            operation.OrderBy(new OrderByCriteria(mapper["createdat"].Field, ascending: false));
        }

        operation.ApplyFilter(filter, mapper);
        operation.Where(predicate?.Content);

        WindowResult<MessageDetails, long> windowed =
            await mapper.WindowedFromOperation<long, Message>(operation, DB.CountOver(), ct, filter.Fields);

        return new AsyncPageResponseWriter<MessageDetails>(
            windowed.Items,
            () => windowed.WindowValue,
            filter.Continue
        );
    }


    PredicateExpression<Message> BuildPredicate(long callerId, bool isAdmin, MessageFilter filter) {
        PredicateExpression<Message> predicate = null;

        bool explicitScope = filter.RecipientId?.Length > 0 || filter.AuthorId?.Length > 0;
        if (explicitScope) {
            if (filter.RecipientId?.Length > 0) {
                long[] recipientIds = filter.RecipientId;
                predicate &= new PredicateExpression<Message>(m => m.RecipientId.In(recipientIds));
            }
            if (filter.AuthorId?.Length > 0) {
                long[] authorIds = filter.AuthorId;
                predicate &= new PredicateExpression<Message>(m => m.AuthorId.In(authorIds));
            }
        } else {
            long scopeId = callerId;
            predicate &= filter.IncludeAuthored
                ? new PredicateExpression<Message>(m => m.RecipientId == scopeId || m.AuthorId == scopeId)
                : new PredicateExpression<Message>(m => m.RecipientId == scopeId);
        }

        if (!isAdmin) {
            long scopeId = callerId;
            predicate &= new PredicateExpression<Message>(m => m.AuthorId == scopeId || m.RecipientId == scopeId);
        }

        return predicate;
    }


    /// <inheritdoc />
    public Task Delete(long callerId, bool isAdmin, long id, CancellationToken ct = default) => units.RunAsync(async work => {
        Message message = await database.Load<Message>(m => m.RecipientId).Where(m => m.Id == id).ExecuteEntityAsync(work.Transaction);
        DeleteOperation<Message> operation = database.Delete<Message>();
        if (isAdmin)
            operation.Where(message => message.Id == id);
        else
            operation.Where(message => message.Id == id && message.RecipientId == callerId);
        if (await operation.ExecuteAsync(work.Transaction) == 0)
            throw new NotFoundException<Message>(id);
        work.RecordMessage(message.RecipientId);
    }, serializable: false, ct);


    /// <inheritdoc />
    public async Task<long[]> ExistingIds(long[] ids) {
        List<long> existing = new();
        await foreach (Message message in database.Load<Message>(m => m.Id).Where(m => m.Id.In(ids)).ExecuteEntitiesAsync())
            existing.Add(message.Id);
        return existing.ToArray();
    }
}
