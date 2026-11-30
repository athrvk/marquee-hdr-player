namespace Marquee.Core.Playback;

/// <summary>
/// Where Retry starts (design "Error card and Retry", settled question 2): the position when the error was first raised,
/// or, if a seek was in flight, its target (a queued skip's target before the one in flight). One failure raises up to two
/// errors (the source's and Media Foundation's); the first one's start is kept.
/// <list type="bullet">
/// <item><b>Epochs.</b> Each <see cref="Take"/> (a Retry) starts a new epoch. A capture is tagged with the epoch of the
/// pipeline it comes from (read when that pipeline was attached), and a capture from an older epoch is ignored: an error the
/// old pipeline raises while a Retry is replacing it can't stand in for the new pipeline's first real failure.</item>
/// <item><b>Pending start.</b> A Retry's own start stays pending until the new pipeline's start seek lands
/// (<see cref="StartLanded"/>): a Retry that fails before then (the open fails, or the start seek stalls and gives up) keeps
/// that start instead of the player's position, which doesn't show it yet. A start of 0 needs no seek, so it is never
/// pending: the player's position is right from the first sample.</item>
/// </list>
/// Any thread.
/// </summary>
public sealed class RetryPoint
{
    private readonly object _gate = new();
    private int _epoch;
    private TimeSpan? _captured, _pending;

    /// <summary>The current epoch: tag a pipeline with it when it is attached, and pass it to <see cref="Capture"/>.</summary>
    public int Epoch
    {
        get { lock (_gate) return _epoch; }
    }

    /// <summary>
    /// Records the start unless one is already recorded or <paramref name="epoch"/> is not the current one:
    /// <paramref name="queued"/>, else <paramref name="inFlight"/>, else a Retry's start that hasn't landed yet, else
    /// <paramref name="position"/>. Call it before the skips are released (a release drops their targets). A failed open
    /// passes a zero position. True if it recorded.
    /// </summary>
    public bool Capture(int epoch, TimeSpan? queued, TimeSpan? inFlight, TimeSpan position)
    {
        lock (_gate)
        {
            if (epoch != _epoch || _captured is not null) return false;
            var start = queued ?? inFlight ?? _pending ?? position;
            _captured = start < TimeSpan.Zero ? TimeSpan.Zero : start;
            return true;
        }
    }

    /// <summary>
    /// For a Retry: the recorded start (null when nothing failed since the last take), which is cleared; a new epoch begins,
    /// and the start stays pending until <see cref="StartLanded"/> (unless it is 0).
    /// </summary>
    public TimeSpan? Take()
    {
        lock (_gate)
        {
            _epoch++;
            var start = _captured;
            _captured = null;
            if (start is { } s) _pending = s > TimeSpan.Zero ? s : null;
            return start;
        }
    }

    /// <summary>
    /// The Retry's start is in effect (its seek landed, or it needed none): the player's position counts again. A start
    /// already recorded stays.
    /// </summary>
    public void StartLanded()
    {
        lock (_gate) _pending = null;
    }
}
