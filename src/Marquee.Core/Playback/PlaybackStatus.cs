using Marquee.Core.IO;

namespace Marquee.Core.Playback;

/// <summary>
/// What the user should see about the stream's health: a buffering line once playback has been starved for
/// <see cref="BufferingDelay"/>, and a one-line error when the source failed for good.
/// <para>
/// Starved means the player is out of data while playing: Media Foundation reports buffering, or the source has a sample
/// request waiting on the pump or a seek in progress (<see cref="OnStarvation"/>), and playback is not paused (the
/// player reports Paused and no Play is pending: Media Foundation holds a Play behind a start waiting on the network, see
/// <see cref="PlayIntent"/>). It counts
/// from when the first of them starts until neither holds; a seek meanwhile doesn't restart the count (it doesn't end
/// starvation). A shorter blip never shows. The byte source retrying alone is not starvation (the
/// read-ahead keeps playing through an outage); only a failed source matters here, and it ends starvation for good.
/// </para>
/// Inputs may be called from any thread. <see cref="Changed"/> is raised on the calling thread (or the timer's), outside
/// the lock; handlers must be quick and marshal to the UI themselves.
/// </summary>
public sealed class PlaybackStatus(TimeProvider clock) : IDisposable
{
    public static readonly TimeSpan BufferingDelay = TimeSpan.FromSeconds(1);

    private readonly object _gate = new();
    private bool _buffering, _starved, _failed, _show;
    private PlayIntent _intent; // paused: the player reports Paused and no Play is pending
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

    /// <summary>A source state: only Failed matters (it ends starvation); Retrying and Streaming are diagnostics.</summary>
    public void OnSourceState(SourceState state) => Update(() =>
    {
        if (state is SourceState.Failed) _failed = true;
    });

    /// <summary>The source has (true) or no longer has (false) a sample request waiting on the pump.</summary>
    public void OnStarvation(bool starved) => Update(() => _starved = starved);

    /// <summary>
    /// The player reports Paused (true) or any other state (false): starvation while paused never shows the line. A
    /// reported Paused is no pause while a Play is pending (<see cref="PlayIntent"/>).
    /// </summary>
    public void OnPaused(bool paused) => Update(() => _intent.OnPlayerPaused(paused));

    /// <summary>The player reports Playing: a pending Play is done.</summary>
    public void OnPlaying() => Update(() => _intent.OnPlaying());

    /// <summary>
    /// Play was asked of the player (the toggle, or the app's own start). The player may hold it behind a start waiting on
    /// the network and keep reporting Paused; the user is no longer paused, so the 1 s count runs from here.
    /// </summary>
    public void OnPlayRequested() => Update(() => _intent.PlayRequested());

    /// <summary>Pause was asked of the player: a pending Play is dropped.</summary>
    public void OnPauseRequested() => Update(() => _intent.PauseRequested());

    /// <summary>
    /// The player reports the media ended (MediaEnded): a pending Play goes with the item, as on the screen. Returns whether
    /// it is a real end. An end after (or with) a source failure is not one: at the give-up Media Foundation can raise it
    /// with the position jumped to the duration, and it must neither show Finished nor clear the resume point; the error
    /// card stays. <see cref="Reset"/> (a Retry) makes the next end real again. <paramref name="sourceFailed"/> is the source's
    /// own word (the pump records its end reason before it ends the streams), for a MediaEnded that beats the failure
    /// callbacks.
    /// </summary>
    public bool OnMediaEnded(bool sourceFailed = false)
    {
        bool real = false;
        Update(() =>
        {
            _intent.Clear();
            real = !_failed && !sourceFailed;
        });
        return real;
    }

    public void OnEnded(EndReason reason, string? detail)
    {
        if (reason != EndReason.SourceFailed) return; // the demuxer finishing is not an error, nor "finished"
        Update(() =>
        {
            _failed = true;
            _error = ErrorMessages.From(detail);
            _rawDetail = detail;
        });
    }

    /// <summary>
    /// Starts afresh for a new pipeline (Retry): clears the failure, the error and starvation, and cancels the pending
    /// buffering timer. The pause stays (the player reports it); a pending Play goes (the new item's start asks again).
    /// <see cref="Changed"/> fires for a cleared error or line.
    /// </summary>
    public void Reset() => Update(() =>
    {
        _intent.Clear();
        _failed = false;
        _error = null;
        _rawDetail = null;
        _buffering = false;
        _starved = false;
    });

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

    private bool Starved => (_buffering || _starved) && !_intent.Paused && !_failed;

    private void Update(Action apply)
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
            else if (!wasStarved && !_show)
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
