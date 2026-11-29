using Microsoft.Extensions.Time.Testing;

namespace Marquee.Core.Tests.IO;

/// <summary>
/// A <see cref="FakeTimeProvider"/> that records every timer created on it (stall timeouts, backoff delays), in order,
/// so a test can tell which timer the code under test is parked on and advance exactly to it. Time moves only when
/// the test calls <see cref="FakeTimeProvider.Advance"/>.
/// </summary>
public sealed class TestClock : FakeTimeProvider
{
    private readonly object _gate = new();
    private readonly List<ArmedTimer> _timers = [];

    /// <summary>A timer created at fake time <see cref="ArmedAt"/> to fire <see cref="DueTime"/> later.</summary>
    public sealed class ArmedTimer(DateTimeOffset armedAt, TimeSpan dueTime)
    {
        private int _fired;

        public DateTimeOffset ArmedAt { get; } = armedAt;

        public TimeSpan DueTime { get; } = dueTime;

        public bool Fired => Volatile.Read(ref _fired) != 0;

        internal void MarkFired() => Volatile.Write(ref _fired, 1);
    }

    public int TimersCreated
    {
        get
        {
            lock (_gate)
            {
                return _timers.Count;
            }
        }
    }

    public ArmedTimer Timer(int index)
    {
        lock (_gate)
        {
            return _timers[index];
        }
    }

    public ArmedTimer LastTimer
    {
        get
        {
            lock (_gate)
            {
                return _timers[^1];
            }
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var armed = new ArmedTimer(GetUtcNow(), dueTime);
        lock (_gate)
        {
            _timers.Add(armed);
        }

        return base.CreateTimer(
            s =>
            {
                armed.MarkFired();
                callback(s);
            },
            state,
            dueTime,
            period);
    }

    /// <summary>Advances the clock to the moment <paramref name="timer"/> is due (it must not have fired yet).</summary>
    public void AdvanceTo(ArmedTimer timer)
    {
        Assert.False(timer.Fired, "the timer already fired");
        TimeSpan left = timer.ArmedAt + timer.DueTime - GetUtcNow();
        Assert.True(left > TimeSpan.Zero, $"the timer was already due ({left})");
        Advance(left);
    }
}

/// <summary>Condition waits for tests. The bound only catches a hang; it is never what a test measures.</summary>
public static class Guard
{
    /// <summary>Generous on purpose: reaching it means the code under test hung, never that it was slow.</summary>
    public static readonly TimeSpan HangGuard = TimeSpan.FromSeconds(30);

    public static void WaitUntil(Func<bool> condition, string what) =>
        Assert.True(SpinWait.SpinUntil(condition, HangGuard), $"hung: {what}");

    /// <summary>
    /// <see cref="WaitUntil"/> without blocking the calling thread, for tests that wait on a MediaPlayer. It polls (the
    /// conditions are counters and states with no event of their own); the poll interval is never what a test measures.
    /// </summary>
    public static async Task WaitUntilAsync(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow + HangGuard;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"hung: {what}");
            await Task.Delay(10).ConfigureAwait(false);
        }
    }

    /// <summary>Awaits <paramref name="task"/> under the hang guard.</summary>
    public static async Task<T> ResultAsync<T>(Task<T> task, string what)
    {
        Assert.True(await Task.WhenAny(task, Task.Delay(HangGuard)).ConfigureAwait(false) == task, $"hung: {what}");
        return await task.ConfigureAwait(false);
    }

    /// <summary>Awaits <paramref name="task"/> under the hang guard.</summary>
    public static async Task CompletedAsync(Task task, string what)
    {
        Assert.True(await Task.WhenAny(task, Task.Delay(HangGuard)).ConfigureAwait(false) == task, $"hung: {what}");
        await task.ConfigureAwait(false);
    }

    public static T Result<T>(Task<T> task, string what)
    {
        Assert.True(task.Wait(HangGuard), $"hung: {what}");
        return task.Result;
    }

    public static void Completed(Task task, string what) =>
        Assert.True(Task.WaitAny([task], HangGuard) == 0, $"hung: {what}");
}
