using System.Collections.Concurrent;
using Moq;

namespace Backend.tests.Fixtures;

/// <summary>A time source whose one-shot timers fire only when the test says so.</summary>
public sealed class SlackDeadlineClock : TimeProvider {
    readonly ConcurrentQueue<(TimeSpan Due, TimerCallback Callback, object? State)> timers = new();

    /// <summary>Fires every timer which was set to the given time.</summary>
    /// <param name="due">The time the timers were set to.</param>
    /// <returns>The number of fired timers.</returns>
    public int Fire(TimeSpan due) {
        (TimeSpan Due, TimerCallback Callback, object? State)[] matching = timers.Where(timer => timer.Due == due).ToArray();
        foreach ((TimeSpan Due, TimerCallback Callback, object? State) timer in matching)
            timer.Callback(timer.State);
        return matching.Length;
    }

    /// <inheritdoc />
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) {
        timers.Enqueue((dueTime, callback, state));
        return Mock.Of<ITimer>();
    }
}
