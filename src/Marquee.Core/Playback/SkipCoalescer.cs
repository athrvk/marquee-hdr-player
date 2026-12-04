namespace Marquee.Core.Playback;

/// <summary>What the caller does after <see cref="SkipCoalescer.Scrub"/>.</summary>
public enum ScrubAction { None, SetNow, TryRetarget, Queued }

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
/// <item><see cref="Scrub"/> (M4: the bar's line, Watch again): an absolute target. Idle, it is set now; with a seek in
/// flight it replaces any queued skip and the caller asks the source to retarget the open seek (<see cref="OnRetargeted"/>
/// when it did); during an audio switch it is queued like a press.</item>
/// <item><see cref="Release"/> (playback or the seek's start request failed, the window closed) and a landing overdue by <see cref="LandingTimeout"/>
/// (checked at the next press) drop both, so ← / → never die for the session.</item>
/// <item>An audio switch (<see cref="BeginAudioSwitch"/> to <see cref="EndAudioSwitch"/>): Media Foundation runs 2, sometimes
/// 3, seeks of its own, and each lands. None of those landings is a skip's: <see cref="OnLanded"/> is ignored, and a press
/// only moves the queued target (built on the queued, else the in-flight target, else the position), as during a seek in
/// flight. When the switch is in effect the seek in flight counts as landed and the queued target is the one to set.
/// <see cref="Release"/> and the same timeout end a switch too, raising <see cref="AudioSwitchEnded"/>. The timeout runs
/// from the pick, or, for a pick made while paused (Media Foundation holds that switch until Play), from
/// <see cref="OnPlaying"/>: a paused switch never times out, so a skip pressed while paused waits for it.</item>
/// </list>
/// Thread-safe. It never touches the player: the caller sets the returned position (on the UI thread).
/// </summary>
public sealed class SkipCoalescer(TimeProvider clock, Action<string>? log = null)
{
    /// <summary>← goes back 5 s (owner ruling 4).</summary>
    public static readonly TimeSpan BackStep = TimeSpan.FromSeconds(5);

    /// <summary>→ goes forward 10 s (owner ruling 4).</summary>
    public static readonly TimeSpan ForwardStep = TimeSpan.FromSeconds(10);

    /// <summary>
    /// How long a seek may stay in flight before ← / → stop waiting for it: just above the longest real stall (8 s with no
    /// bytes, then 90 s of retries before the source gives up, which releases the coalescer anyway). A safety net only.
    /// </summary>
    public static readonly TimeSpan LandingTimeout = TimeSpan.FromSeconds(100);

    private static readonly TimeSpan EndMargin = TimeSpan.FromSeconds(0.5);

    private readonly object _gate = new();
    private TimeSpan? _inFlight, _queued;
    private long _issuedAt;
    private bool _switching, _switchClockRunning;
    private bool _resync; // the seek in flight is the audio resync's (meaningful only while _inFlight is set; Issue clears it)
    private long _switchStartedAt;

    /// <summary>The target in flight, or null when idle.</summary>
    public TimeSpan? InFlight { get { lock (_gate) return _inFlight; } }

    /// <summary>The target queued behind the one in flight, or null.</summary>
    public TimeSpan? Queued { get { lock (_gate) return _queued; } }

    /// <summary>
    /// True while the seek in flight is an audio resync (<see cref="Resync"/>). Cleared by its landing, by a scrub taking it
    /// over (<see cref="OnRetargeted"/>), by <see cref="EndAudioSwitch"/>, <see cref="Release"/> and the landing timeout.
    /// </summary>
    public bool InFlightIsResync
    {
        get
        {
            (string? Message, bool EndedSwitch) released;
            bool resync;
            lock (_gate)
            {
                released = ExpireStale();
                resync = _inFlight is not null && _resync;
            }
            Finish(released);
            return resync;
        }
    }

    /// <summary>Nothing in flight, nothing queued and no audio switch: the player is not mid-seek (a stale seek or switch expires first).</summary>
    public bool IsIdle
    {
        get
        {
            (string? Message, bool EndedSwitch) released;
            bool idle;
            lock (_gate)
            {
                released = ExpireStale();
                idle = _inFlight is null && _queued is null && !_switching;
            }
            Finish(released);
            return idle;
        }
    }

    /// <summary>
    /// The late resume jump (a title looked up after the open) may be set now: nothing is queued, and what is in flight, if
    /// anything, is only an audio resync. The jump then goes through <see cref="Scrub"/>, which takes the resync's seek over, so
    /// the jump is not lost behind a resync the user never asked for. Any other seek in flight, or a queued skip, means the
    /// user came first and the jump is dropped.
    /// </summary>
    public bool LateJumpMayGo
    {
        get
        {
            (string? Message, bool EndedSwitch) released;
            bool may;
            lock (_gate)
            {
                released = ExpireStale();
                may = (_inFlight is null || _resync) && _queued is null;
            }
            Finish(released);
            return may;
        }
    }

    /// <summary>
    /// The audio resync (M9): the seek the app issues itself to make a new audio offset take effect. Only when idle (nothing in
    /// flight or queued, no audio switch): <paramref name="target"/> is then in flight, marked (<see cref="InFlightIsResync"/>),
    /// and used exactly as given (the caller chose it with <c>SeekClamp</c>; no clamp here). False, with nothing changed, when
    /// not idle, or when <paramref name="duration"/> is zero or less (unknown). The caller sets the position and, as for a
    /// press, reports the landing through <see cref="OnLanded"/>.
    /// </summary>
    public bool Resync(TimeSpan target, TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero) return false;
        (string? Message, bool EndedSwitch) released;
        bool issued = false;
        lock (_gate)
        {
            released = ExpireStale();
            if (_inFlight is null && _queued is null && !_switching)
            {
                Issue(target);
                _resync = true;
                issued = true;
            }
        }
        Finish(released);
        return issued;
    }

    /// <summary>A press of <paramref name="delta"/>: the position to set now, or null (queued, or nothing to do).</summary>
    public TimeSpan? Press(TimeSpan delta, TimeSpan position, TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero) return null;
        (string? Message, bool EndedSwitch) released = default;
        try
        {
            lock (_gate)
            {
                if (SwitchExpired())
                    released = ClearExpiredSwitch();
                else if (_inFlight is not null && clock.GetElapsedTime(_issuedAt) >= LandingTimeout)
                    released = Clear($"no landing within {LandingTimeout.TotalSeconds:0} s");
                if (_switching || _inFlight is not null)
                {
                    // A seek in flight or an audio switch: only the queued target moves, one clamped step at a time.
                    var from = _inFlight ?? position;
                    var next = Clamp((_queued ?? from) + delta, duration);
                    _queued = next == from ? null : next;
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
            Finish(released);
        }
    }

    /// <summary>
    /// A scrub (or Watch again): an absolute <paramref name="target"/>, clamped like a press. What the caller does next:
    /// <list type="bullet">
    /// <item><see cref="ScrubAction.None"/>: nothing. The duration is unknown (nothing changes), or the target is the seek
    /// already in flight (any queued skip is dropped: the absolute target replaces it; e.g. a double-click's second click).</item>
    /// <item><see cref="ScrubAction.SetNow"/>: idle; set the position to <see cref="InFlight"/> (the clamped target, now in flight).</item>
    /// <item><see cref="ScrubAction.TryRetarget"/>: a seek is in flight; the target replaces any queued skip (<see cref="Queued"/>).
    /// Ask the source to move the open seek there; on success call <see cref="OnRetargeted"/>, otherwise it stays queued and
    /// <see cref="OnLanded"/> issues it.</item>
    /// <item><see cref="ScrubAction.Queued"/>: an audio switch holds; the target replaces any queued skip and is set by
    /// <see cref="EndAudioSwitch"/>.</item>
    /// </list>
    /// </summary>
    public ScrubAction Scrub(TimeSpan target, TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero) return ScrubAction.None;
        (string? Message, bool EndedSwitch) released = default;
        try
        {
            lock (_gate)
            {
                // The same expiry rules as a press, so a stale seek or switch can't trap scrubs.
                if (SwitchExpired())
                    released = ClearExpiredSwitch();
                else if (_inFlight is not null && clock.GetElapsedTime(_issuedAt) >= LandingTimeout)
                    released = Clear($"no landing within {LandingTimeout.TotalSeconds:0} s");
                var clamped = Clamp(target, duration);
                if (_switching)
                {
                    _queued = clamped;
                    return ScrubAction.Queued;
                }
                if (_inFlight is { } flying)
                {
                    if (clamped == flying)
                    {
                        _queued = null;
                        return ScrubAction.None;
                    }
                    _queued = clamped;
                    return ScrubAction.TryRetarget;
                }
                Issue(clamped);
                return ScrubAction.SetNow;
            }
        }
        finally
        {
            Finish(released);
        }
    }

    /// <summary>
    /// The source moved the seek in flight to <paramref name="target"/> (after <see cref="ScrubAction.TryRetarget"/>): when it is
    /// still the queued target, it becomes the seek in flight (its landing clock restarts: the retargeted seek reads afresh)
    /// and nothing is queued. Otherwise (its landing came first, or a later scrub replaced it) nothing changes.
    /// </summary>
    public void OnRetargeted(TimeSpan target)
    {
        lock (_gate)
        {
            if (_switching || _queued != target) return;
            _queued = null;
            Issue(target);
        }
    }

    /// <summary>
    /// A seek landed on <paramref name="landedTarget"/> (the source's reported target): the queued target to set now (it is
    /// now in flight), or null. A queued target equal to the landed one is dropped, not issued again: a retargeted seek
    /// can land before the caller's <see cref="OnRetargeted"/>.
    /// </summary>
    public TimeSpan? OnLanded(TimeSpan landedTarget)
    {
        (string? Message, bool EndedSwitch) released = default;
        try
        {
            lock (_gate)
            {
                if (SwitchExpired()) released = ClearExpiredSwitch();
                if (_switching) return null; // one of the audio switch's own seeks
                if (_inFlight is null) return null; // a seek this did not issue (e.g. the seek test's)
                if (_queued is { } next)
                {
                    _queued = null;
                    if (next == landedTarget)
                    {
                        _inFlight = null; // it just landed: idle
                        return null;
                    }
                    Issue(next);
                    return next;
                }
                _inFlight = null;
                return null;
            }
        }
        finally
        {
            Finish(released);
        }
    }

    /// <summary>
    /// True from <see cref="BeginAudioSwitch"/> until <see cref="EndAudioSwitch"/>, <see cref="Release"/>, or the timeout
    /// (<see cref="LandingTimeout"/> after the switch's clock started). Reading it when the timeout has passed ends the hold
    /// (logged, and <see cref="AudioSwitchEnded"/> is raised), as a press or a landing would: one expiry rule for all three.
    /// </summary>
    public bool AudioSwitchInFlight
    {
        get
        {
            (string? Message, bool EndedSwitch) released = default;
            bool switching;
            lock (_gate)
            {
                if (SwitchExpired()) released = ClearExpiredSwitch();
                switching = _switching;
            }
            Finish(released);
            return switching;
        }
    }

    /// <summary>
    /// The audio-switch hold ended without the switch taking effect: <see cref="Release"/>, or the timeout. Not raised by
    /// <see cref="EndAudioSwitch"/> (the caller acts on that itself). Raised on the calling thread, outside the lock;
    /// exceptions from handlers are swallowed.
    /// </summary>
    public event Action? AudioSwitchEnded;

    /// <summary>
    /// An audio switch was asked for (its seeks are Media Foundation's): landings are ignored until it is in effect.
    /// <paramref name="waitsForPlay"/>: the pick was made while paused, and Media Foundation runs the switch only at Play, so
    /// the timeout starts at <see cref="OnPlaying"/>, not now.
    /// </summary>
    public void BeginAudioSwitch(bool waitsForPlay = false)
    {
        lock (_gate)
        {
            _switching = true;
            _switchClockRunning = !waitsForPlay;
            _switchStartedAt = clock.GetTimestamp();
        }
    }

    /// <summary>
    /// Playback is Playing: a switch that was waiting for Play starts its timeout now. A switch whose timeout is already
    /// running is not extended (Playing comes again after buffering).
    /// </summary>
    public void OnPlaying()
    {
        lock (_gate)
        {
            if (!_switching || _switchClockRunning) return;
            _switchClockRunning = true;
            _switchStartedAt = clock.GetTimestamp();
        }
    }

    /// <summary>
    /// The audio switch is in effect (its seeks have landed): the seek in flight, if any, counts as landed, and the queued
    /// target, if any, is the one to set now (it is now in flight). Null, and nothing changes, when no switch is in flight.
    /// </summary>
    public TimeSpan? EndAudioSwitch()
    {
        lock (_gate)
        {
            if (!_switching) return null;
            _switching = _switchClockRunning = false;
            _inFlight = null;
            if (_queued is not { } next) return null;
            _queued = null;
            Issue(next);
            return next;
        }
    }

    /// <summary>Drops the seek in flight, the queued one and an audio switch (logged when there was one): ← / → start afresh.</summary>
    public void Release(string reason)
    {
        (string? Message, bool EndedSwitch) released;
        lock (_gate) released = Clear(reason);
        Finish(released);
    }

    private void Issue(TimeSpan target)
    {
        _inFlight = target;
        _resync = false;
        _issuedAt = clock.GetTimestamp();
    }

    /// <summary>Under the lock: the hold is on, its clock is running, and the timeout has passed since the clock started.</summary>
    private bool SwitchExpired() =>
        _switching && _switchClockRunning && clock.GetElapsedTime(_switchStartedAt) >= LandingTimeout;

    /// <summary>Under the lock: releases a switch or a seek in flight that is past its timeout (as a press does).</summary>
    private (string? Message, bool EndedSwitch) ExpireStale()
    {
        if (SwitchExpired()) return ClearExpiredSwitch();
        if (_inFlight is not null && clock.GetElapsedTime(_issuedAt) >= LandingTimeout)
            return Clear($"no landing within {LandingTimeout.TotalSeconds:0} s");
        return default;
    }

    private (string? Message, bool EndedSwitch) ClearExpiredSwitch() =>
        Clear($"the audio switch was not in effect within {LandingTimeout.TotalSeconds:0} s");

    /// <summary>
    /// Drops all three; the line to log (outside the lock), or null when nothing was in flight, and whether an audio switch
    /// was held (then <see cref="AudioSwitchEnded"/> is raised, outside the lock).
    /// </summary>
    private (string? Message, bool EndedSwitch) Clear(string reason)
    {
        if (_inFlight is null && !_switching) return default;
        var (flying, queued, switching) = (_inFlight, _queued, _switching);
        _inFlight = _queued = null;
        _switching = _switchClockRunning = false;
        var what = new List<string>();
        if (switching) what.Add("the audio switch");
        if (flying is { } f) what.Add($"the seek in flight to {f}");
        if (queued is { } q) what.Add($"the queued {q}");
        return ($"released {string.Join(" and ", what)}: {reason}", switching);
    }

    /// <summary>Outside the lock: logs a release and raises <see cref="AudioSwitchEnded"/> when it ended a switch.</summary>
    private void Finish((string? Message, bool EndedSwitch) released)
    {
        if (released.Message is { } message)
        {
            try { log?.Invoke(message); }
            catch { /* logging must not break skipping */ }
        }
        if (!released.EndedSwitch) return;
        try { AudioSwitchEnded?.Invoke(); }
        catch { /* a subscriber must not break skipping */ }
    }

    private static TimeSpan Clamp(TimeSpan target, TimeSpan duration)
    {
        var last = duration - EndMargin;
        if (last < TimeSpan.Zero) last = TimeSpan.Zero;
        return target < TimeSpan.Zero ? TimeSpan.Zero : target > last ? last : target;
    }
}
