namespace Marquee.Core.Playback;

/// <summary>
/// Where ← / → skips go, with at most one seek in flight and at most one queued behind it.
/// <list type="bullet">
/// <item>No seek in flight: a press builds on the current position, clamped to [0, duration − 0.5 s], and that target is
/// set (it is now in flight). Nothing happens when the duration is unknown or the press would not move.</item>
/// <item>A seek in flight (it can sit behind a network stall for a long time): a press builds on the queued target, else
/// on the in-flight one, one clamped step at a time, and only updates the queued target. It sets no new Position, so a
/// held key can't pile up seeks.</item>
/// <item><see cref="OnLanded"/> (the in-flight seek's start was reported): the queued target, if any and not the one that
/// just landed, is the one seek to set next (it is now in flight); otherwise the coalescer is idle again.</item>
/// <item><see cref="Release"/> (playback or the seek's start request failed, the window closed) and a landing overdue by <see cref="LandingTimeout"/>
/// (checked at the next press) drop both, so ← / → never die for the session.</item>
/// </list>
/// Thread-safe. It never touches the player: the caller sets the returned position (on the UI thread).
/// </summary>
public sealed class SkipCoalescer(TimeProvider clock, Action<string>? log = null)
{
    public static readonly TimeSpan Step = TimeSpan.FromSeconds(10);

    /// <summary>
    /// How long a seek may stay in flight before ← / → stop waiting for it: just above the longest real stall (8 s with no
    /// bytes, then 90 s of retries before the source gives up, which releases the coalescer anyway). A safety net only.
    /// </summary>
    public static readonly TimeSpan LandingTimeout = TimeSpan.FromSeconds(100);

    private static readonly TimeSpan EndMargin = TimeSpan.FromSeconds(0.5);

    private readonly object _gate = new();
    private TimeSpan? _inFlight, _queued;
    private long _issuedAt;

    /// <summary>The target in flight, or null when idle.</summary>
    public TimeSpan? InFlight { get { lock (_gate) return _inFlight; } }

    /// <summary>The target queued behind the one in flight, or null.</summary>
    public TimeSpan? Queued { get { lock (_gate) return _queued; } }

    /// <summary>A press of <paramref name="delta"/>: the position to set now, or null (queued, or nothing to do).</summary>
    public TimeSpan? Press(TimeSpan delta, TimeSpan position, TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero) return null;
        string? released = null;
        try
        {
            lock (_gate)
            {
                if (_inFlight is not null && clock.GetElapsedTime(_issuedAt) >= LandingTimeout)
                    released = Clear($"no landing within {LandingTimeout.TotalSeconds:0} s");
                if (_inFlight is { } flying)
                {
                    var next = Clamp((_queued ?? flying) + delta, duration);
                    _queued = next == flying ? null : next;
                    return null;
                }
                var target = Clamp(position + delta, duration);
                if (target == position) return null;
                Issue(target);
                return target;
            }
        }
        finally
        {
            Log(released);
        }
    }

    /// <summary>A seek landed: the queued target to set now (it is now in flight), or null.</summary>
    public TimeSpan? OnLanded()
    {
        lock (_gate)
        {
            if (_inFlight is null) return null; // a seek this did not issue (e.g. the seek test's)
            if (_queued is { } next)
            {
                _queued = null;
                Issue(next);
                return next;
            }
            _inFlight = null;
            return null;
        }
    }

    /// <summary>Drops the seek in flight and the queued one (logged when there was one): ← / → start afresh.</summary>
    public void Release(string reason)
    {
        string? released;
        lock (_gate) released = Clear(reason);
        Log(released);
    }

    private void Issue(TimeSpan target)
    {
        _inFlight = target;
        _issuedAt = clock.GetTimestamp();
    }

    /// <summary>Drops both; the line to log (outside the lock), or null when nothing was in flight.</summary>
    private string? Clear(string reason)
    {
        if (_inFlight is not { } flying) return null;
        var queued = _queued;
        _inFlight = _queued = null;
        return $"released the seek in flight to {flying}{(queued is { } q ? $" and the queued {q}" : "")}: {reason}";
    }

    private void Log(string? message)
    {
        if (message is null) return;
        try { log?.Invoke(message); }
        catch { /* logging must not break skipping */ }
    }

    private static TimeSpan Clamp(TimeSpan target, TimeSpan duration)
    {
        var last = duration - EndMargin;
        if (last < TimeSpan.Zero) last = TimeSpan.Zero;
        return target < TimeSpan.Zero ? TimeSpan.Zero : target > last ? last : target;
    }
}
