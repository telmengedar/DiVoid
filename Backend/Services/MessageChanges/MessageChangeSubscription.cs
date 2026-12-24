using Backend.Models.Auth;
using Backend.Services.Auth;
using Backend.Services.ChangeStreams;

namespace Backend.Services.MessageChanges;

internal sealed class MessageChangeSubscription : ChangeSubscription {
    readonly IApiKeyService keys;
    readonly HttpContext context;

    internal MessageChangeSubscription(ChangeHub owner, string coverage, IApiKeyService keys, HttpContext context, long keyId, long userId)
        : base(owner, coverage, keyId, userId) {
        this.keys = keys;
        this.context = context;
    }

    internal async Task AuthorizeAsync(CancellationToken cancellationToken) {
        ApiKeyDetails authority = await MessageChangeAuthority.ReadAsync(context, keys, KeyId, UserId, cancellationToken);
        ArmExpiry(authority.ExpiresAt);
    }

    /// <inheritdoc />
    protected override void Select(ChangeRecord change) {
        if (change.RecipientId == UserId)
            Invalidate();
    }

    /// <inheritdoc />
    protected override async Task<bool> AdmitAsync(bool data, CancellationToken cancellationToken) {
        if (data)
            await MessageChangeAuthority.ReadAsync(context, keys, KeyId, UserId, cancellationToken);
        return await base.AdmitAsync(data, cancellationToken);
    }
}
