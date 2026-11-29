using Marquee.Core.IO;

namespace Marquee.Core.Playback;

/// <summary>
/// What the user should see about the stream's health: a buffering line once playback has been starved for
/// <see cref="BufferingDelay"/>, and a one-line error when the source failed for good.
/// <para>
/// Starvation is either the Media Foundation session buffering or the byte source retrying; it counts from when the
/// first of them starts until both have ended. A shorter blip never shows. A failed source ends starvation for good
/// (a Retrying just before a Failed must not flash "Buffering").
/// </para>
/// Inputs may be called from any thread. <see cref="Changed"/> is raised on the calling thread (or the timer's), outside
/// the lock; handlers must be quick and marshal to the UI themselves.
/// </summary>
public sealed class PlaybackStatus(TimeProvider clock) : IDisposable
{
    public static readonly TimeSpan BufferingDelay = TimeSpan.FromSeconds(1);

    private readonly object _gate = new();
    private bool _buffering, _retrying, _failed, _show;
    private string? _error, _rawDetail;
    private bool _disposed;
    private ITimer? _timer;
    private int _epoch; // identifies the pending timer, so a stale callback does nothing

    /// <summary>True once starvation has lasted 1 s; false when it ends.</summary>
    public bool ShowBuffering { get { lock (_gate) return _show; } }

    /// <summary>The one-line cause once the source failed for good, else null.</summary>
    public string? Error { get { lock (_gate) return _error; } }

    /// <summary>The raw failure detail behind <see cref="Error"/>, for the log only (never the UI).</summary>
    public string? RawErrorDetail { get { lock (_gate) return _rawDetail; } }

    public event Action? Changed;

    public void OnBufferingStarted() => Update(() => _buffering = true);

    public void OnBufferingEnded() => Update(() => _buffering = false);

    public void OnSourceState(SourceState state) => Update(() =>
    {
        switch (state)
        {
            case SourceState.Retrying: _retrying = !_failed; break;
            case SourceState.Streaming: _retrying = false; break;
            case SourceState.Failed: _retrying = false; _failed = true; break;
        }
    });

    public void OnEnded(EndReason reason, string? detail)
    {
        if (reason != EndReason.SourceFailed) return; // the demuxer finishing is not an error, nor "finished"
        Update(() =>
        {
            _failed = true;
            _retrying = false;
            _error = ErrorMessages.From(detail);
            _rawDetail = detail;
        });
    }

    /// <summary>A seek restarts the 1 s wait if playback is starved but the line isn't showing yet.</summary>
    public void OnSeek() => Update(() => { }, restartWait: true);

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _epoch++;
            _timer?.Dispose();
            _timer = null;
        }
    }

    private bool Starved => (_buffering || _retrying) && !_failed;

    private void Update(Action apply, bool restartWait = false)
    {
        bool changed;
        lock (_gate)
        {
            if (_disposed) return;
            bool wasStarved = Starved, wasShown = _show, hadError = _error is not null;
            apply();
            bool starved = Starved;
            if (!starved)
            {
                CancelTimer();
                _show = false;
            }
            else if ((!wasStarved || restartWait) && !_show)
            {
                CancelTimer();
                int epoch = _epoch;
                _timer = clock.CreateTimer(_ => OnDelayElapsed(epoch), null, BufferingDelay, Timeout.InfiniteTimeSpan);
            }
            changed = _show != wasShown || (_error is not null) != hadError;
        }
        if (changed) Changed?.Invoke();
    }

    private void OnDelayElapsed(int epoch)
    {
        lock (_gate)
        {
            if (_disposed || epoch != _epoch || !Starved || _show) return;
            _show = true;
        }
        Changed?.Invoke();
    }

    private void CancelTimer()
    {
        _epoch++;
        _timer?.Dispose();
        _timer = null;
    }

}
