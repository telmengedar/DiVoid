using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Backend.Models.Messages;
using Backend.Models.Teams;
using Backend.Services.Messages;
using Pooshit.Json;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;
using Pooshit.Ocelot.Tokens;

namespace Backend.Services.Teams;

/// <summary>Streams caller-owned outbound bytes and binds them to existing logical receipts.</summary>
public sealed partial class TeamsMessageService {
    /// <summary>Local single-PUT compatibility ceiling: 191 times 320 KiB, below 60 MiB.</summary>
    public const long MaxFileSendBytes = 62_586_880;

    const long FileRetentionSeconds = 30 * 24 * 60 * 60;

    static long FileNow => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    sealed class FileData {

        /// <summary>The private file.</summary>
        public TeamsFileDescriptor File { get; set; }

        /// <summary>The private chunks.</summary>
        public int Chunks { get; set; }

        /// <summary>The private description.</summary>
        public string Description { get; set; }

        /// <summary>The private route.</summary>
        public TeamsSend Route { get; set; }

        /// <summary>The private actor id.</summary>
        public string ActorId { get; set; }

        /// <summary>The private aad id.</summary>
        public string AadId { get; set; }

        /// <summary>The private context.</summary>
        public string Context { get; set; }

        /// <summary>The private consent payload.</summary>
        public string ConsentPayload { get; set; }

        /// <summary>The private consent payload hash.</summary>
        public string ConsentPayloadHash { get; set; }

        /// <summary>The private consent card activity id.</summary>
        public string ConsentCardActivityId { get; set; }

        /// <summary>The private final activity id.</summary>
        public string FinalActivityId { get; set; }

        /// <summary>The private upload confirmed.</summary>
        public bool UploadConfirmed { get; set; }

        /// <summary>The private upload url.</summary>
        public string UploadUrl { get; set; }

        /// <summary>The private content url.</summary>
        public string ContentUrl { get; set; }

        /// <summary>The private unique id.</summary>
        public string UniqueId { get; set; }

        /// <summary>The private provider name.</summary>
        public string ProviderName { get; set; }

        /// <summary>The private file type.</summary>
        public string FileType { get; set; }

        /// <summary>The private file tenant id.</summary>
        public string FileTenantId { get; set; }

        /// <summary>The private early callback.</summary>
        public string EarlyCallback { get; set; }

        /// <summary>The private error stage.</summary>
        public string ErrorStage { get; set; }

        /// <summary>The private error code.</summary>
        public string ErrorCode { get; set; }
    }

    static string FileKey(long caller, long message, Guid id) => Digest("teams-outbound-file/v1", caller.ToString(), message.ToString(), id.ToString("D"));

    static FileData FileState(TeamsFileTransfer row) => Json.Read<FileData>(row.Data);

    Task<TeamsFileTransfer> LoadFile(long caller, long message, Guid id, Transaction transaction = null) {
        string key = FileKey(caller, message, id);
        return database.Load<TeamsFileTransfer>().Where(row => row.Key == key && row.CallerId == caller).ExecuteEntityAsync(transaction);
    }

    static void ValidateFile(TeamsFileDescriptor file) {
        if (file == null || string.IsNullOrWhiteSpace(file.Name) || file.Name.Length > 200 || file.Name is "." or ".." ||
            file.Name.Any(c => char.IsControl(c) || c is '/' or '\\') ||
            !MediaTypeHeaderValue.TryParse(file.ContentType, out MediaTypeHeaderValue mime) || mime.MediaType.Contains('*') ||
            file.Size <= 0 || file.Sha256?.Length != 64 || file.Sha256.Any(c => !"0123456789abcdef".Contains(c)))
            throw SendError(HttpStatusCode.BadRequest, "invalid-file", "Supply a basename, MIME type, positive size and lowercase SHA256.");
        if (file.Size > MaxFileSendBytes)
            throw SendError(HttpStatusCode.RequestEntityTooLarge, "file-too-large", "The local single-PUT limit is 62586880 bytes.");
    }

    static bool SameFile(TeamsFileDescriptor a, TeamsFileDescriptor b) => a != null && b != null && a.Name == b.Name &&
        a.ContentType == b.ContentType && a.Size == b.Size && a.Sha256 == b.Sha256;

    /// <summary>Checks ordinary initiating authority before a multipart body is read.</summary>
    /// <param name="callerId">The authenticated initiating caller.</param>
    /// <param name="messageId">Zero for free sends, otherwise the original replyable origin.</param>
    /// <param name="operationId">The caller-persisted logical UUID.</param>
    /// <returns>The current ordinary authority check.</returns>
    public async Task AuthorizeFileStageAsync(long callerId, long messageId, Guid operationId) {
        if (messageId == 0) {
            if (operationId == Guid.Empty || operationId.ToString("D")[14] != '4' || "89ab".IndexOf(operationId.ToString("D")[19]) < 0)
                throw SendError(HttpStatusCode.BadRequest, "invalid-body", "A saved UUIDv4 is required.");
            await AuthorizeSendAsync(callerId);
        } else {
            ReplyKey(operationId);
            await AuthorizedOrigin(callerId, messageId);
        }
    }

    /// <summary>Streams, measures and atomically publishes one immutable outbound payload.</summary>
    /// <param name="callerId">The authenticated initiating caller.</param>
    /// <param name="messageId">Zero for free sends, otherwise the original replyable origin.</param>
    /// <param name="operationId">The caller-persisted logical UUID.</param>
    /// <param name="descriptor">The exact claimed filename, MIME, size and digest.</param>
    /// <param name="bytes">The bounded binary part, never base64 JSON.</param>
    /// <param name="ct">Request cancellation.</param>
    /// <returns>The safe stage receipt without a native effect.</returns>
    public async Task<TeamsFileReceipt> StageFileAsync(long callerId, long messageId, Guid operationId,
        TeamsFileDescriptor descriptor, Stream bytes, CancellationToken ct) {
        await AuthorizeFileStageAsync(callerId, messageId, operationId);
        ValidateFile(descriptor);
        TeamsFileTransfer row = await LoadFile(callerId, messageId, operationId);
        if (row != null) {
            if (!SameFile(FileState(row).File, descriptor)) throw SendError(HttpStatusCode.Conflict, "file-conflict", "The UUID already identifies another file.");
            if (row.Stage == "staging") throw SendError(HttpStatusCode.Conflict, "file-staging", "Another staging attempt owns this UUID.");
            if (row.ExpiresAt <= FileNow) throw SendError(HttpStatusCode.Conflict, "file-expired", "The staged operation has expired.");
            await VerifyFileStream(descriptor, bytes, null, ct);
            return FileReceipt(row);
        }
        FileData data = new() { File = descriptor };
        row = new() { Key = FileKey(callerId, messageId, operationId), CallerId = callerId, MessageId = messageId,
            OperationId = operationId.ToString("D"), Stage = "staging", AttemptId = Guid.NewGuid().ToString("N"),
            LeaseUntil = FileNow + 115, ExpiresAt = FileNow + FileRetentionSeconds, Data = Json.WriteString(data) };
        if (messageId != 0) {
            TeamsMessageOrigin origin = await AuthorizedOrigin(callerId, messageId);
            if (origin.ExpiresAt.HasValue) row.ExpiresAt = Math.Min(row.ExpiresAt, origin.ExpiresAt.Value);
        }
        try {
            await database.Insert<TeamsFileTransfer>().Columns(x => x.Key, x => x.CallerId, x => x.MessageId, x => x.OperationId,
                x => x.Stage, x => x.AttemptId, x => x.LeaseUntil, x => x.ExpiresAt, x => x.Data)
                .Values(row.Key, callerId, messageId, row.OperationId, row.Stage, row.AttemptId, row.LeaseUntil, row.ExpiresAt, row.Data).ExecuteAsync();
        } catch (Exception exception) when (IsUniqueViolation(exception)) {
            throw SendError(HttpStatusCode.Conflict, "file-staging", "Another staging attempt owns this UUID.");
        }
        try {
            data.Chunks = await VerifyFileStream(descriptor, bytes, async (ordinal, chunk, token) => {
                token.ThrowIfCancellationRequested();
                await MessageService.Transact(database, async transaction => {
                    long held = await database.Update<TeamsFileTransfer>().Set(x => x.LeaseUntil == row.LeaseUntil)
                        .Where(x => x.Key == row.Key && x.Stage == "staging" && x.AttemptId == row.AttemptId && x.ExpiresAt > FileNow && x.LeaseUntil > FileNow).ExecuteAsync(transaction);
                    if (held != 1) throw new IOException("File staging claim is unavailable.");
                    string key = Digest(row.Key, row.AttemptId, ordinal.ToString());
                    await database.Insert<TeamsFileChunk>().Columns(x => x.Key, x => x.OwnerKey, x => x.AttemptId, x => x.Ordinal, x => x.Bytes)
                        .Values(key, row.Key, row.AttemptId, ordinal, chunk).ExecuteAsync(transaction);
                    return true;
                });
            }, ct);
            await AuthorizeFileStageAsync(callerId, messageId, operationId);
            await MoveFile(row, data, "ready", "staging");
            return FileReceipt(row);
        } catch {
            data.ErrorCode = "staging-failed"; data.ErrorStage = "staging";
            await MoveFile(row, data, "failed", "staging");
            await DeleteFileChunks(row);
            throw SendError(HttpStatusCode.BadRequest, "invalid-file", "File staging did not verify complete size and SHA256.");
        }
    }

    static async Task<int> VerifyFileStream(TeamsFileDescriptor file, Stream stream, Func<int, byte[], CancellationToken, Task> write, CancellationToken ct) {
        using CancellationTokenSource budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(100));
        return (await TeamsPrivateChunkWriter.CopyAsync(stream, MaxFileSendBytes, file.Size, file.Sha256, write, budget.Token)).chunks;
    }

    Task<long> DeleteFileChunks(TeamsFileTransfer row) => database.Delete<TeamsFileChunk>().Where(x => x.OwnerKey == row.Key).ExecuteAsync();

    static TeamsFileReceipt FileReceipt(TeamsFileTransfer row) {
        FileData data = FileState(row);
        return new() { Stage = row.Stage, Name = data.File.Name, ContentType = data.File.ContentType, Size = data.File.Size,
            Sha256 = data.File.Sha256, ExpiresAt = row.ExpiresAt, ConsentCardActivityId = data.ConsentCardActivityId,
            UploadConfirmed = data.UploadConfirmed, FinalActivityId = data.FinalActivityId, ErrorStage = data.ErrorStage, ErrorCode = data.ErrorCode };
    }

    async Task<TeamsFileReceipt> FileReceiptAsync(long caller, long message, Guid id) {
        TeamsFileTransfer row = await LoadFile(caller, message, id);
        return row?.BodyHash == null ? null : FileReceipt(row);
    }

    async Task MoveFile(TeamsFileTransfer row, FileData data, string stage, string previous, Transaction transaction = null) {
        string serialized = Json.WriteString(data);
        long now = FileNow;
        long changed = await database.Update<TeamsFileTransfer>().Set(x => x.Stage == stage, x => x.Data == serialized,
            x => x.BodyHash == row.BodyHash, x => x.ContextHash == row.ContextHash, x => x.LeaseUntil == row.LeaseUntil)
            .Where(x => x.Key == row.Key && x.Stage == previous && x.AttemptId == row.AttemptId && x.Data == row.Data && (previous != "staging" || stage == "failed" || x.LeaseUntil > now)).ExecuteAsync(transaction);
        if (changed != 1) throw SendError(HttpStatusCode.Conflict, "file-state-conflict", "Another operation owns this file stage.");
        row.Stage = stage; row.Data = serialized;
    }
}
