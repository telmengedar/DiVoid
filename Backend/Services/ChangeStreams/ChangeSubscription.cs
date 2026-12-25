using System.Threading.Channels;

namespace Backend.Services.ChangeStreams;

/// <summary>One live change stream of an API key and the changes it waits for.</summary>
internal abstract class ChangeSubscription : IAsyncDisposable {
    readonly ChangeHub owner;
    readonly string coverage;
    readonly Channel<bool> dirty = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) {
        FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true, AllowSynchronousContinuations = false
    });
    readonly CancellationTokenSource cancellation = new();
    readonly TaskCompletionSource<Task> stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    ChangeStreamDeadline deadline;
    volatile bool closed;
    int cancellationStarted;
    bool disposed;

    protected ChangeSubscription(ChangeHub owner, string coverage, long keyId, long userId) {
        this.owner = owner;
        this.coverage = coverage;
        KeyId = keyId;
        UserId = userId;
    }

    internal long KeyId { get; }

    internal long UserId { get; }

    internal DateTime? ExpiresAt { get; private set; }

    internal bool Expired => ExpiresAt.HasValue && ExpiresAt.Value <= DateTime.UtcNow;

    internal bool Closed => closed;

    internal ChannelReader<bool> Reader => dirty.Reader;

    internal void ArmExpiry(DateTime? expiresAt) {
        ExpiresAt = expiresAt;
        deadline = new ChangeStreamDeadline(expiresAt, () => Closed, () => owner.Remove(this));
        deadline.Arm();
    }

    internal void Apply(ChangeRecord change) {
        if (change.UserId == UserId || change.KeyId == KeyId)
            Close();
        else if (!Closed)
            Select(change);
    }

    protected abstract void Select(ChangeRecord change);

    protected void Invalidate() => dirty.Writer.TryWrite(true);

    protected virtual Task<bool> AdmitAsync(bool data, CancellationToken cancellationToken) => Task.FromResult(owner.Admit(this));

    internal void Close() {
        closed = true;
        dirty.Writer.TryComplete();
    }

    internal void Cancel() {
        if (Interlocked.Exchange(ref cancellationStarted, 1) == 0)
            stopped.SetResult(cancellation.CancelAsync());
    }

    internal Task StreamAsync(HttpContext context, CancellationToken cancellationToken) =>
        ChangeStreamWriter.RunAsync(context, Reader,
            $"event:ready\ndata:{{\"version\":1,\"coverage\":\"{coverage}\",\"replay\":false,\"resyncRequired\":true}}\n\n",
            AdmitAsync, cancellation.Token, cancellationToken);

    /// <inheritdoc />
    public async ValueTask DisposeAsync() {
        if (disposed)
            return;
        disposed = true;
        owner.Remove(this);
        if (deadline != null)
            await deadline.DisposeAsync();
        await (await stopped.Task);
        cancellation.Dispose();
    }
}
