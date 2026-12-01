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
            _failed = false; // playing again (a Retry): the source works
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
    /// The source gave up (SourceFailed): saves the last good point now, then stops saving and ignores <see cref="OnEnded"/>
    /// until playback runs again (<see cref="OnPlaying"/>, after a Retry). Media Foundation can report the position jumped to
    /// the duration, and an end after it, at the give-up: neither may overwrite or clear the point. File I/O: call it off the
    /// source's thread.
    /// </summary>
    public void OnSourceFailed()
    {
        TrySaveNow();
        lock (_gate) _failed = true;
        StopTimer();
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
