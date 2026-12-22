using Moq;

namespace Backend.tests.Fixtures;

/// <summary>A time source whose timer fires only when the test says so.</summary>
public sealed class SlackTickingClock : TimeProvider {
    readonly TaskCompletionSource created = new(TaskCreationOptions.RunContinuationsAsynchronously);
    TimerCallback? callback;
    object? state;

    /// <summary>Completes once the timer was asked for.</summary>
    public Task TimerCreated => created.Task;

    /// <summary>Fires the timer once.</summary>
    public void Tick() => callback!(state);

    /// <inheritdoc />
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) {
        this.callback = callback;
        this.state = state;
        created.SetResult();
        return Mock.Of<ITimer>();
    }
}
