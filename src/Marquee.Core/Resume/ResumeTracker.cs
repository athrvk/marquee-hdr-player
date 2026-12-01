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
    private bool _playedOnce, _ended, _disposed;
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

    public TimeSpan? OnLateIdentity(ResumeKey key)
    {
        lock (_gate)
        {
            _key = key;
            if (_lateUsed || _userSeeked || _opened is not { } opened) return null;
            if (clock.GetUtcNow() - opened > LateIdentityWindow) return null;
            _lateUsed = true;
        }
        return ResumePolicy.StartFor(store.Get(key));
    }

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

    public void SaveNow()
    {
        ResumeKey? key;
        lock (_gate)
        {
            if (!_playedOnce || _ended) return;
            key = _key;
        }
        if (key is null) return;
        try
        {
            if (playback() is { } p && p.Duration > TimeSpan.Zero) store.Save(key, p.Position, p.Duration);
        }
        catch (Exception ex)
        {
            log?.Invoke($"resume save failed: {ex.Message}");
        }
    }

    public void OnEnded()
    {
        ResumeKey? key;
        lock (_gate)
        {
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
