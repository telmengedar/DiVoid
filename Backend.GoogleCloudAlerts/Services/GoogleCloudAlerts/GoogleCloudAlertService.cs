using System.Data;
using Backend.Models.GoogleCloudAlerts;
using Backend.Services.Messages;
using Backend.Services.Transactions;
using Pooshit.Ocelot.Entities;

namespace Backend.Services.GoogleCloudAlerts;

/// <inheritdoc />
public sealed class GoogleCloudAlertService : IGoogleCloudAlertService {
    const int Attempts = 5;

    readonly IEntityManager database;
    readonly IMessageService messages;
    readonly UnitOfWorkRunner units;
    readonly GoogleCloudAlertOptions options;

    /// <summary>Creates the alert delivery.</summary>
    /// <param name="database">The application database.</param>
    /// <param name="messages">The inbox insertion service.</param>
    /// <param name="units">The unit-of-work runner.</param>
    /// <param name="options">Recipient and tag.</param>
    public GoogleCloudAlertService(IEntityManager database, IMessageService messages, UnitOfWorkRunner units, GoogleCloudAlertOptions options) {
        this.database = database;
        this.messages = messages;
        this.units = units;
        this.options = options;
    }

    /// <inheritdoc />
    public async Task<GoogleCloudAlertNotice?> ReceiveAsync(long authorId, GoogleCloudAlert alert, CancellationToken cancellationToken) {
        for (int attempt = 1;; attempt++) {
            try {
                return await units.RunAsync(work => DeliverAsync(authorId, alert, work), false, cancellationToken);
            } catch (Exception exception) when (attempt < Attempts &&
                                                (exception is DBConcurrencyException || UnitOfWorkRunner.IsUniqueViolation(exception))) {
            }
        }
    }

    async Task<GoogleCloudAlertNotice?> DeliverAsync(long authorId, GoogleCloudAlert alert, UnitOfWork work) {
        GoogleCloudAlertNotice? notice = alert.Test ? GoogleCloudAlertNotice.Test : await RecordAsync(alert, work);
        if (notice != null)
            await messages.Insert(authorId, GoogleCloudAlertText.Compose(alert, notice.Value, options), work);
        return notice;
    }

    async Task<GoogleCloudAlertNotice?> RecordAsync(GoogleCloudAlert alert, UnitOfWork work) {
        string id = alert.IncidentId;
        bool closed = alert.Closed;
        long closedAt = closed ? alert.EndedAt : 0;

        GoogleCloudIncident known = await database.Load<GoogleCloudIncident>()
            .Where(incident => incident.IncidentId == id)
            .ExecuteEntityAsync(work.Transaction);
        if (known == null) {
            await database.Insert<GoogleCloudIncident>()
                .Columns(incident => incident.IncidentId, incident => incident.Closed, incident => incident.ClosedAt)
                .Values(id, closed, closedAt)
                .ExecuteAsync(work.Transaction);
            return closed ? GoogleCloudAlertNotice.Closed : GoogleCloudAlertNotice.Open;
        }

        if (known.Closed == closed && known.ClosedAt == closedAt)
            return null;

        bool wasClosed = known.Closed;
        long wasClosedAt = known.ClosedAt;
        long changed = await database.Update<GoogleCloudIncident>()
            .Set(incident => incident.Closed == closed, incident => incident.ClosedAt == closedAt)
            .Where(incident => incident.IncidentId == id && incident.Closed == wasClosed && incident.ClosedAt == wasClosedAt)
            .ExecuteAsync(work.Transaction);
        if (changed == 0)
            throw new DBConcurrencyException("The incident changed while its alert was delivered.");
        return closed ? GoogleCloudAlertNotice.Closed : GoogleCloudAlertNotice.Reopened;
    }
}
