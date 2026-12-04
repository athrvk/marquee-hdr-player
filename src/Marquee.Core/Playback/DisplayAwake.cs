namespace Marquee.Core.Playback;

/// <summary>Holds and releases the request that keeps the display and the system awake (Windows: an execution state).</summary>
public interface IAwakeRequest
{
    /// <summary>Keeps the display and the system awake until <see cref="Release"/>. False when Windows refused.</summary>
    bool Hold();

    /// <summary>Lets Windows blank the display and sleep again.</summary>
    void Release();
}

/// <summary>
/// Whether Marquee keeps the display awake: while playing (the play intent is Play, a held Play included, and the item has
/// neither ended nor failed) and the window is not minimised, in any window state. Paused, the Finished and error cards, no
/// item (the ready screen), a minimised window and the close all release it. Pure decision plus transition bookkeeping; the
/// caller calls <see cref="Evaluate"/> on the thread the request belongs to (Windows' execution state is per thread: the UI
/// thread) whenever an input may have changed.
/// </summary>
public sealed class DisplayAwake(IAwakeRequest request, Action<string> log)
{
    private bool _held, _closed, _saverLogged, _failedLogged;

    /// <summary>The display is being kept awake.</summary>
    public bool Held => _held;

    /// <summary>
    /// The decision: whether to hold, and the reason for the log line. <paramref name="status"/> is
    /// <see cref="MediaControlsModel.From"/>'s (the intent-aware play state).
    /// </summary>
    public static (bool Hold, string Reason) Decide(MediaStatus status, bool minimised) => status switch
    {
        MediaStatus.Closed => (false, "no item"),
        MediaStatus.Paused => (false, "paused"),
        MediaStatus.Stopped => (false, "ended or failed"),
        _ when minimised => (false, "minimised"),
        _ => (true, "playing"),
    };

    /// <summary>Applies the decision; logs and acts only on a change of hold. No effect after <see cref="Close"/>.</summary>
    public void Evaluate(MediaStatus status, bool minimised)
    {
        if (_closed) return;
        var (hold, reason) = Decide(status, minimised);
        Apply(hold, reason);
    }

    /// <summary>The window is closing: released, and later evaluations do nothing.</summary>
    public void Close()
    {
        if (_closed) return;
        Apply(false, "closing");
        _closed = true;
    }

    /// <summary>
    /// A screen saver or monitor-power request reached the window (a WM_SYSCOMMAND): true to swallow it, which is while the
    /// display is held. Logged once per held period.
    /// </summary>
    public bool ShouldBlockScreenSaver()
    {
        if (!_held) return false;
        if (!_saverLogged)
        {
            _saverLogged = true;
            log("display: screen saver blocked");
        }
        return true;
    }

    private void Apply(bool hold, string reason)
    {
        if (hold == _held) return;
        if (hold)
        {
            // A refused Hold is not held: the next evaluation retries; the failure is logged once per run of failures.
            if (!request.Hold())
            {
                if (!_failedLogged) log("display: keep awake failed (SetThreadExecutionState returned 0)");
                _failedLogged = true;
                return;
            }
            _failedLogged = false;
        }
        else
        {
            request.Release();
            _saverLogged = false;
        }
        _held = hold;
        log($"display: {(hold ? "kept awake" : "released")} ({reason})");
    }
}
