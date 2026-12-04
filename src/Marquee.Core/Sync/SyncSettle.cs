namespace Marquee.Core.Sync;

/// <summary>
/// The debounce behind a sync change (M9): the value is applied at once, but the expensive part (the resync seek, the save,
/// the subtitle re-time) waits until the keys go quiet. <see cref="Changed"/> (re)starts one timer; <see cref="Settled"/> is raised
/// once, <see cref="Delay"/> after the last change. Thread-safe; <see cref="Settled"/> is raised on the timer's thread, so the app
/// marshals to the UI thread first.
/// </summary>
public sealed class SyncSettle(TimeProvider clock) : IDisposable
{
    /// <summary>The quiet period after the last change.</summary>
    public static readonly TimeSpan Delay = TimeSpan.FromMilliseconds(500);

    private readonly object _gate = new();
    private ITimer? _timer;
    private bool _pending, _disposed;
    private long _lastChangeAt;

    /// <summary>Raised once per quiet period, on the timer's thread, outside the lock. A throwing handler is swallowed.</summary>
    public event Action? Settled;

    /// <summary>True from a <see cref="Changed"/> until its settle (or a <see cref="Flush"/>).</summary>
    public bool Running { get { lock (_gate) return _pending; } }

    /// <summary>A change was made: (re)starts the one timer.</summary>
    public void Changed()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _pending = true;
            _lastChangeAt = clock.GetTimestamp();
            if (_timer is null) _timer = clock.CreateTimer(OnTimer, null, Delay, Timeout.InfiniteTimeSpan);
            else _timer.Change(Delay, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>
    /// Stops the timer without raising <see cref="Settled"/>: true when a change was pending (the close path saves it then).
    /// </summary>
    public bool Flush()
    {
        lock (_gate)
        {
            bool was = _pending;
            _pending = false;
            _timer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            return was;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _pending = false;
            _timer?.Dispose();
            _timer = null;
        }
    }

    private void OnTimer(object? state)
    {
        lock (_gate)
        {
            if (_disposed || !_pending) return; // flushed or disposed while the callback was queued
            // A callback that was already queued when a newer change re-armed the timer: wait out the rest of the period.
            var remaining = Delay - clock.GetElapsedTime(_lastChangeAt);
            if (remaining > TimeSpan.Zero)
            {
                _timer?.Change(remaining, Timeout.InfiniteTimeSpan);
                return;
            }
            _pending = false;
        }
        try { Settled?.Invoke(); }
        catch { /* a handler must not break the next settle */ }
    }
}
