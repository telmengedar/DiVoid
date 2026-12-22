using System.Security.Cryptography;
using System.Text;
using Backend.Services.Transactions;
using Microsoft.Data.Sqlite;
using Npgsql;
using Pooshit.Ocelot.Clients;

namespace Backend.Services.Teams;

/// <summary>Keys, conflict detection and retried commits shared by the Teams records.</summary>
static class TeamsPersistence {
    /// <summary>Hashes the length-prefixed values into one identity key.</summary>
    /// <param name="values">The ordered identity parts.</param>
    /// <returns>The hexadecimal SHA256.</returns>
    internal static string Digest(params string[] values) {
        using MemoryStream bytes = new();
        using (BinaryWriter writer = new(bytes, Encoding.UTF8, true))
            foreach (string value in values)
                writer.Write(value);
        return Convert.ToHexString(SHA256.HashData(bytes.ToArray()));
    }

    /// <summary>Identifies a unique-key conflict of either database.</summary>
    /// <param name="exception">The observed failure.</param>
    /// <returns>Whether a unique key was violated.</returns>
    internal static bool IsUniqueViolation(Exception exception) {
        for (Exception current = exception; current != null; current = current.InnerException)
            if (current is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } ||
                current is SqliteException { SqliteExtendedErrorCode: 2067 or 1555 })
                return true;
        return false;
    }

    /// <summary>Derives the key of one caller-owned send.</summary>
    /// <param name="callerId">The sending actor.</param>
    /// <param name="sendId">The logical-send UUID.</param>
    /// <returns>The send key.</returns>
    internal static string SendKey(long callerId, string sendId) => Digest(callerId.ToString(System.Globalization.CultureInfo.InvariantCulture), sendId);

    /// <summary>Formats a nonzero logical-reply UUID.</summary>
    /// <param name="replyId">The supplied UUID.</param>
    /// <returns>The stored key.</returns>
    internal static string ReplyKey(Guid replyId) => replyId == Guid.Empty
        ? throw new ArgumentException("replyId must be a nonzero UUID.", nameof(replyId)) : replyId.ToString("D");

    /// <summary>Commits one observation, retrying concurrent conflicts, and wakes the worker.</summary>
    /// <param name="units">The unit-of-work runner.</param>
    /// <param name="action">The observation writes.</param>
    /// <param name="cancellationToken">The request cancellation.</param>
    /// <returns>The result of the committed attempt.</returns>
    internal static async Task<T> ObserveTransaction<T>(UnitOfWorkRunner units, Func<Transaction, Task<T>> action, CancellationToken cancellationToken) {
        for (int attempt = 0; ; ++attempt) {
            cancellationToken.ThrowIfCancellationRequested();
            try {
                T result = await units.RunAsync(action);
                TeamsAttachmentCaptureWorker.Wake();
                return result;
            } catch (Exception exception) when (attempt < 3 &&
                (exception is System.Data.DBConcurrencyException || IsUniqueViolation(exception))) {
            }
        }
    }
}
