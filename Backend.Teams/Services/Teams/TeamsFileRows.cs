using Backend.Models.Teams;
using Pooshit.Json;
using Pooshit.Ocelot.Clients;
using Pooshit.Ocelot.Entities;

namespace Backend.Services.Teams;

/// <summary>Reads file transfer rows for the file, reply and send operations.</summary>
static class TeamsFileRows {
    /// <summary>Derives the key of one logical file operation.</summary>
    /// <param name="caller">The initiating actor.</param>
    /// <param name="message">The original inbox identifier, or zero.</param>
    /// <param name="id">The logical operation UUID.</param>
    /// <returns>The row key.</returns>
    internal static string FileKey(long caller, long message, Guid id) => TeamsPersistence.Digest("teams-outbound-file/v1", caller.ToString(), message.ToString(), id.ToString("D"));

    /// <summary>Reads the stored state of a transfer row.</summary>
    /// <param name="row">The transfer row.</param>
    /// <returns>The file state.</returns>
    internal static TeamsFileData FileState(TeamsFileTransfer row) => Json.Read<TeamsFileData>(row.Data);

    /// <summary>Loads the caller-owned transfer of one logical operation.</summary>
    /// <param name="database">The application database.</param>
    /// <param name="caller">The initiating actor.</param>
    /// <param name="message">The original inbox identifier, or zero.</param>
    /// <param name="id">The logical operation UUID.</param>
    /// <param name="transaction">The optional transaction.</param>
    /// <returns>The row, or null.</returns>
    internal static Task<TeamsFileTransfer> LoadFile(IEntityManager database, long caller, long message, Guid id, Transaction transaction = null) {
        string key = FileKey(caller, message, id);
        return database.Load<TeamsFileTransfer>().Where(row => row.Key == key && row.CallerId == caller).ExecuteEntityAsync(transaction);
    }

    /// <summary>Projects the safe receipt of a transfer row.</summary>
    /// <param name="row">The transfer row.</param>
    /// <returns>The receipt.</returns>
    internal static TeamsFileReceipt FileReceipt(TeamsFileTransfer row) {
        TeamsFileData data = FileState(row);
        return new() {
            Stage = row.Stage,
            Name = data.File.Name,
            ContentType = data.File.ContentType,
            Size = data.File.Size,
            Sha256 = data.File.Sha256,
            ExpiresAt = row.ExpiresAt,
            ConsentCardActivityId = data.ConsentCardActivityId,
            UploadConfirmed = data.UploadConfirmed,
            FinalActivityId = data.FinalActivityId,
            ErrorStage = data.ErrorStage,
            ErrorCode = data.ErrorCode
        };
    }

    /// <summary>Reads the file receipt of a claimed logical operation.</summary>
    /// <param name="database">The application database.</param>
    /// <param name="caller">The initiating actor.</param>
    /// <param name="message">The original inbox identifier, or zero.</param>
    /// <param name="id">The logical operation UUID.</param>
    /// <returns>The receipt, or null.</returns>
    internal static async Task<TeamsFileReceipt> FileReceiptAsync(IEntityManager database, long caller, long message, Guid id) {
        TeamsFileTransfer row = await LoadFile(database, caller, message, id);
        return row?.BodyHash == null ? null : FileReceipt(row);
    }
}
