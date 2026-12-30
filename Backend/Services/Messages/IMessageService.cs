using System.Threading;
using System.Threading.Tasks;
using Backend.Models.Messages;
using Backend.Services.Transactions;
using Pooshit.AspNetCore.Services.Formatters.DataStream;

namespace Backend.Services.Messages;

/// <summary>
/// service used to manage messages between users
/// </summary>
public interface IMessageService {

    /// <summary>
    /// creates a new message.
    /// the <paramref name="callerId"/> is always written as the author regardless of any
    /// <c>AuthorId</c> value in <paramref name="details"/> — clients cannot impersonate.
    /// </summary>
    /// <param name="callerId">id of the authenticated user sending the message</param>
    /// <param name="details">message data; only RecipientId, Subject, and Body are used</param>
    /// <param name="ct">ends the wait and the write when the caller is gone</param>
    /// <returns>details of the persisted message including server-assigned Id and CreatedAt</returns>
    Task<MessageDetails> Create(long callerId, MessageDetails details, CancellationToken ct = default);

    /// <summary>
    /// validates and inserts a message inside a caller-supplied unit of work
    /// </summary>
    /// <param name="callerId">id of the author</param>
    /// <param name="details">message data; only RecipientId, Subject, and Body are used</param>
    /// <param name="work">unit of work the insert joins</param>
    /// <returns>id of the persisted message</returns>
    Task<long> Insert(long callerId, MessageDetails details, UnitOfWork work);

    /// <summary>
    /// gets a single message by id.
    /// applies row-level authorization: the caller must be admin, the author, or the recipient.
    /// </summary>
    /// <param name="callerId">id of the authenticated caller</param>
    /// <param name="isAdmin">whether the caller holds the admin permission</param>
    /// <param name="id">id of the message to retrieve</param>
    /// <returns>details of the message</returns>
    Task<MessageDetails> GetById(long callerId, bool isAdmin, long id);

    /// <summary>
    /// lists messages visible to the caller.
    /// non-admin callers see only messages where they are the author or the recipient.
    /// caller-supplied filters in <paramref name="filter"/> are ANDed on top of that scope.
    /// default sort is createdat DESC when filter.Sort is empty.
    /// </summary>
    /// <param name="callerId">id of the authenticated caller</param>
    /// <param name="isAdmin">whether the caller holds the admin permission</param>
    /// <param name="filter">paging, sort, and id filters to apply</param>
    /// <param name="ct">cancellation token bound to the HTTP request lifetime</param>
    /// <returns>streamed page of message details</returns>
    Task<AsyncPageResponseWriter<MessageDetails>> ListPaged(long callerId, bool isAdmin, MessageFilter filter = null, CancellationToken ct = default);

    /// <summary>
    /// deletes a message.
    /// only the recipient or an admin may delete; sender cannot recall.
    /// collapses "not found" and "caller not allowed to delete" into a single NotFoundException
    /// per the optimistic-delete pattern used throughout this codebase.
    /// </summary>
    /// <param name="callerId">id of the authenticated caller</param>
    /// <param name="isAdmin">whether the caller holds the admin permission</param>
    /// <param name="id">id of the message to delete</param>
    /// <param name="ct">ends the wait and the write when the caller is gone</param>
    Task Delete(long callerId, bool isAdmin, long id, CancellationToken ct = default);

    /// <summary>
    /// returns the subset of the given message ids whose messages still exist.
    /// applies no authorization; for internal callers only.
    /// </summary>
    /// <param name="ids">bounded set of message ids to check</param>
    /// <returns>ids of the messages that exist</returns>
    Task<long[]> ExistingIds(long[] ids);
}
