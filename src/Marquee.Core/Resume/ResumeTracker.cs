namespace Marquee.Core.Resume;

/// <summary>
/// Ties one playback to the resume store: the start position, the late-identity jump, the Home undo window and
/// the periodic save. Saves run on the timer thread.
/// </summary>
public sealed class ResumeTracker(ResumeStore store, TimeProvider clock, Func<(TimeSpan Position, TimeSpan Duration)?> playback,
    Action<string>? log = null) : IDisposable
{
    public static readonly TimeSpan SaveEvery = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan LateIdentityWindow = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan UndoWindow = TimeSpan.FromSeconds(60);

    private readonly object _gate = new();
    private ResumeKey? _key;
    private ITimer? _timer;
    private bool _playedOnce, _ended, _disposed, _failed;
    private DateTimeOffset? _opened, _resumed;
    private bool _userSeeked, _lateUsed, _undone;

    public ResumeKey? Key { get { lock (_gate) return _key; } }

    public TimeSpan? StartFor(ResumeKey key)
    {
        lock (_gate) _key = key;
        return ResumePolicy.StartFor(store.Get(key));
    }

    public void OnOpened()
    {
        lock (_gate) _opened = clock.GetUtcNow();
    }

    /// <summary>
    /// The identity arrived after the open: from now on saves use <paramref name="key"/>. The stored point is read first,
    /// before the key is published, so a save in between (a timer tick, a pause) can't overwrite it with the position near
    /// 0 and make the policy refuse the jump. A start only within 30 s of <see cref="OnOpened"/>, once, and not after a
    /// user seek.
    /// </summary>
    public TimeSpan? OnLateIdentity(ResumeKey key)
    {
        var start = ResumePolicy.StartFor(store.Get(key));
        AfterLateRead?.Invoke();
        lock (_gate)
        {
            _key = key;
            if (_lateUsed || _userSeeked || _opened is not { } opened) return null;
            if (clock.GetUtcNow() - opened > LateIdentityWindow) return null;
            _lateUsed = true;
            return start;
        }
    }

    /// <summary>Test seam: runs in <see cref="OnLateIdentity"/> after the stored point is read, before the key is published.</summary>
    internal Action? AfterLateRead { get; set; }

    public void OnResumed()
    {
        lock (_gate) _resumed = clock.GetUtcNow();
    }

    public bool TryUndo()
    {
        lock (_gate)
        {
            if (_undone || _userSeeked || _resumed is not { } at || clock.GetUtcNow() - at >= UndoWindow) return false;
            _undone = true;
            return true;
        }
    }

    public void OnUserSeek()
    {
        lock (_gate) _userSeeked = true;
    }

    public void OnPlaying()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _playedOnce = true;
            _ended = false;
            _timer ??= clock.CreateTimer(_ => SaveNow(), null, SaveEvery, SaveEvery);
        }
    }

    public void OnPaused()
    {
        StopTimer();
        SaveNow();
    }

    public void SaveNow() => TrySaveNow();

    /// <summary>
    /// <see cref="SaveNow"/>, telling whether a point was handed to the store (the position saved), or null when nothing
    /// was: playback never started, it ended, the identity is unknown, or the playback has no times or duration.
    /// </summary>
    public TimeSpan? TrySaveNow()
    {
        ResumeKey? key;
        lock (_gate)
        {
            if (!_playedOnce || _ended || _failed) return null;
            key = _key;
        }
        if (key is null) return null;
        try
        {
            if (playback() is not { } p || p.Duration <= TimeSpan.Zero) return null;
            // Frozen while the position was read (a failure signal just after the first check): it may be post-jump.
            lock (_gate) { if (_failed) return null; }
            store.Save(key, p.Position, p.Duration);
            return p.Position;
        }
        catch (Exception ex)
        {
            log?.Invoke($"resume save failed: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// The source gave up. Call it at the earliest failure signal, before Media Foundation can end its streams, with the bar's
    /// times read then (<paramref name="lastGood"/>). Synchronously: freezes the tracker (no timer tick, pause or close save
    /// writes the jumped position, and <see cref="OnEnded"/> is ignored) until <see cref="OnRetry"/>
    /// (the failed item's own Playing, a held start landing as the pump ends, never unfreezes it). Returns the store write of the last good point, for the caller to run off
    /// its thread (file I/O), or null when there is nothing to write (already frozen by an earlier signal, playback never
    /// started, no identity, no times, or the position is at or past the duration).
    /// </summary>
    public Action? OnSourceFailed((TimeSpan Position, TimeSpan Duration)? lastGood)
    {
        ResumeKey? key;
        bool write;
        lock (_gate)
        {
            if (_failed) return null; // a later signal of the same failure
            _failed = true;
            key = _key;
            write = _playedOnce && !_ended;
        }
        StopTimer();
        if (!write || key is null || lastGood is not { } p || p.Duration <= TimeSpan.Zero || p.Position >= p.Duration) return null;
        return () =>
        {
            try { store.Save(key, p.Position, p.Duration); }
            catch (Exception ex) { log?.Invoke($"resume save failed: {ex.Message}"); }
        };
    }

    /// <summary>
    /// A Retry is reopening the media: the one thing that unfreezes the tracker after <see cref="OnSourceFailed"/> (the new
    /// pipeline's Playing then resumes the saves). Never from a Playing event: the failed item can report one.
    /// </summary>
    public void OnRetry()
    {
        lock (_gate) _failed = false;
    }

    public void OnEnded()
    {
        ResumeKey? key;
        lock (_gate)
        {
            if (_failed) return; // an end after a source failure is not an end
            _ended = true;
            key = _key;
        }
        StopTimer();
        if (key is not null) store.Clear(key);
    }

    public void Dispose()
    {
        lock (_gate) _disposed = true;
        StopTimer();
    }

    private void StopTimer()
    {
        ITimer? t;
        lock (_gate)
        {
            t = _timer;
            _timer = null;
        }
        t?.Dispose();
    }
}
