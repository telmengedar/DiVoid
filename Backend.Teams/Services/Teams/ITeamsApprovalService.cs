using Backend.Models.Messages;
using Backend.Models.Teams;
using Microsoft.Teams.Apps;
using Pooshit.Ocelot.Clients;

namespace Backend.Services.Teams;

/// <summary>Persists the protected first Teams approval adapter.</summary>
public interface ITeamsApprovalService {
    /// <summary>Registers one immutable tested intent and final native card.</summary>
    /// <param name="body">The closed validated-boundary UTF8 body.</param>
    /// <param name="ct">Request cancellation.</param>
    /// <returns>The protected registered artifact.</returns>
    Task<TeamsApprovalView> RegisterApproval(string body, CancellationToken ct);

    /// <summary>Reads an entitled realm's immutable registration and protected facts.</summary>
    /// <param name="id">The opaque approval identifier.</param>
    /// <returns>The protected registration readback.</returns>
    Task<TeamsApprovalView> GetApproval(string id);

    /// <summary>Reads only safe handler dispatch status.</summary>
    /// <param name="id">The registered reference.</param>
    /// <returns>The reference and fixed send state.</returns>
    Task<Dictionary<string, object>> ApprovalStatus(string id);

    /// <summary>Claims exactly one native send of stored card and destination.</summary>
    /// <param name="id">The immutable registered reference.</param>
    /// <param name="ct">Request cancellation.</param>
    /// <returns>The safe handler dispatch state.</returns>
    Task<Dictionary<string, object>> DispatchApproval(string id, CancellationToken ct);

    /// <summary>Records the decision of a card answer that matches a sent approval.</summary>
    /// <param name="activity">The validated native answer.</param>
    /// <param name="metadata">Its public metadata.</param>
    /// <param name="transaction">The ingest transaction.</param>
    /// <returns>The decision reference, or null.</returns>
    Task<string> MatchApproval(MessageActivity activity, TeamsMessageMetadata metadata, Transaction transaction);

    /// <summary>Reads an immutable native decision through the entitled verifier boundary.</summary>
    /// <param name="id">The registered approval reference.</param>
    /// <param name="decisionRef">The opaque candidate decision reference.</param>
    /// <returns>The closed adapter-private decision evidence.</returns>
    Task<TeamsApprovalProof> ApprovalProof(string id, string decisionRef);
}
