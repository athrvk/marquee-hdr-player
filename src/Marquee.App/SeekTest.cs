using System.Diagnostics;
using Marquee.Core.Playback;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Windows.Media.Playback;

namespace Marquee.App;

/// <summary>
/// Seek acceptance helper: 20 seeded-random seeks across the duration, at least 6 s apart. Each seek is scored from the
/// source's own SeekLanded event (ground truth: where the demuxer actually started), not from the player position, and
/// is followed by a progress check once the player is Playing again. The owner watches the monitor for the DV logo and
/// A/V sync. Only created with <c>--seek-test</c>; the state machine runs on the UI thread (events are marshalled or locked).
/// </summary>
sealed class SeekTest
{
    public static readonly TimeSpan MinDuration = TimeSpan.FromSeconds(30);

    const int Seed = 20260;
    const int Count = 20;
    static readonly TimeSpan Tail = TimeSpan.FromSeconds(10);
    static readonly TimeSpan SeekPeriod = TimeSpan.FromSeconds(6);
    static readonly TimeSpan LandTimeout = TimeSpan.FromSeconds(15);    // issue -> SeekLanded, else unresolved
    static readonly TimeSpan PlayTimeout = TimeSpan.FromSeconds(15);    // SeekLanded -> Playing, else no progress baseline
    static readonly TimeSpan MeasureFor = TimeSpan.FromSeconds(4);
    static readonly TimeSpan MinAdvance = TimeSpan.FromSeconds(2);
    static readonly TimeSpan EarlyLimit = TimeSpan.FromSeconds(4);      // "within a GOP": at most 4 s before the target...
    static readonly TimeSpan LateLimit = TimeSpan.FromSeconds(0.5);     // ...or 0.5 s after it

    enum Phase { Idle, WaitLanded, WaitPlaying, Measuring, Done }

    readonly Window _window;
    readonly MediaPlayer _player;
    readonly MarqueeSource _source;
    readonly PlaybackStatus _status;
    readonly DispatcherQueue _queue;
    readonly DispatcherQueueTimer _timer;
    readonly TimeSpan[] _targets = new TimeSpan[Count];
    readonly Stopwatch _clock = Stopwatch.StartNew();
    readonly object _gate = new();
    readonly List<TimeSpan> _deltas = [];
    int _pass, _outOfGop, _unresolved, _stalled, _noBaseline;

    Phase _phase = Phase.Idle;
    int _n = -1;
    TimeSpan _issuedAt, _landedAt, _baseAt, _baseline;
    volatile bool _buffered;
    // Written on the source's thread, read on the UI thread (under _gate).
    int _landedFor = -1;
    TimeSpan _landedActual, _landedAtRaw;

    public SeekTest(Window window, MediaPlayer player, MarqueeSource source, DispatcherQueue queue, TimeSpan duration, PlaybackStatus status)
    {
        _window = window;
        _player = player;
        _source = source;
        _queue = queue;
        _status = status;
        var rng = new Random(Seed);
        var span = (duration - Tail).TotalSeconds;
        for (var i = 0; i < Count; i++) _targets[i] = TimeSpan.FromSeconds(rng.NextDouble() * span);
        AppLog.Info($"seek test: seed={Seed} count={Count} duration={Fmt(duration)} targets=[{string.Join(" ", _targets.Select(Fmt))}]");

        _timer = queue.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(250);
        _timer.IsRepeating = true;
        _timer.Tick += (_, _) => Step();
    }

    public void Start()
    {
        _source.SeekLanded += OnSeekLanded;
        _player.PlaybackSession.BufferingStarted += OnBufferingStarted;
        _timer.Start();
    }

    public void Stop()
    {
        _timer.Stop();
        _source.SeekLanded -= OnSeekLanded;
        _player.PlaybackSession.BufferingStarted -= OnBufferingStarted;
    }

    /// <summary>MediaFailed / MediaEnded: stop the run and say why. Safe from any thread.</summary>
    public void Abort(string why) => _queue.TryEnqueue(() =>
    {
        if (_phase == Phase.Done) return;
        _phase = Phase.Done;
        Stop();
        _window.Title = "Seek test aborted";
        AppLog.Warn($"seek test aborted after {Math.Max(_n, 0)} of {Count} seeks: {why}");
    });

    void OnSeekLanded(TimeSpan target, TimeSpan actual)
    {
        lock (_gate)
        {
            // Only the seek this test issued: a user skip meanwhile has another target.
            if (_n < 0 || _landedFor == _n || Math.Abs((target - _targets[_n]).TotalMilliseconds) > 50) return;
            _landedFor = _n;
            _landedActual = actual;
            _landedAtRaw = _clock.Elapsed;
        }
    }

    void OnBufferingStarted(MediaPlaybackSession s, object o) => _buffered = true;

    void Step()
    {
        try
        {
            var now = _clock.Elapsed;
            var session = _player.PlaybackSession;
            switch (_phase)
            {
                case Phase.Idle:
                    if (_n + 1 >= Count) { Finish(); return; }
                    if (_n >= 0 && now - _issuedAt < SeekPeriod) return;
                    Issue(session, now);
                    break;

                case Phase.WaitLanded:
                    lock (_gate)
                    {
                        if (_landedFor == _n) { _landedAt = _landedAtRaw; Landed(); return; }
                    }
                    if (now - _issuedAt > LandTimeout)
                    {
                        _unresolved++;
                        AppLog.Warn($"seek {_n + 1}/{Count}: target={Fmt(_targets[_n])} UNRESOLVED: no SeekLanded within {LandTimeout.TotalSeconds:0} s" +
                            $" state={session.PlaybackState} buffering={_buffered}");
                        _phase = Phase.Idle;
                    }
                    break;

                case Phase.WaitPlaying:
                    if (session.PlaybackState == MediaPlaybackState.Playing)
                    {
                        _baseline = session.Position;
                        _baseAt = now;
                        _phase = Phase.Measuring;
                    }
                    else if (now - _landedAt > PlayTimeout)
                    {
                        _noBaseline++;
                        AppLog.Warn($"seek {_n + 1}/{Count}: never reached Playing within {PlayTimeout.TotalSeconds:0} s of landing, state={session.PlaybackState}");
                        _phase = Phase.Idle;
                    }
                    break;

                case Phase.Measuring:
                    if (now - _baseAt < MeasureFor) return;
                    var advanced = session.Position - _baseline;
                    var stalled = advanced < MinAdvance;
                    if (stalled) _stalled++;
                    AppLog.Info($"seek {_n + 1}/{Count}: progress +{advanced.TotalSeconds:0.0} s over {(now - _baseAt).TotalSeconds:0.0} s" + (stalled ? " STALLED" : ""));
                    _phase = Phase.Idle;
                    break;
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn($"seek test step failed: {ex.Message}");
        }
    }

    void Issue(MediaPlaybackSession session, TimeSpan now)
    {
        lock (_gate) _n++;
        _buffered = false;
        _issuedAt = now;
        _landedAt = _baseAt = _baseline = default;
        _window.Title = $"Seek test {_n + 1}/{Count}";
        _status.OnSeek();
        _phase = Phase.WaitLanded;
        session.Position = _targets[_n];
        AppLog.Info($"seek {_n + 1}/{Count}: target={Fmt(_targets[_n])}");
    }

    void Landed()
    {
        var delta = _landedActual - _targets[_n];
        var latency = _landedAt - _issuedAt;
        var within = delta >= -EarlyLimit && delta <= LateLimit;
        _deltas.Add(delta);
        if (within) _pass++; else _outOfGop++;
        AppLog.Info($"seek {_n + 1}/{Count}: actual={Fmt(_landedActual)} delta={delta.TotalSeconds:+0.00;-0.00} s latency={latency.TotalMilliseconds:0} ms " +
            $"buffering={_buffered} {(within ? "within GOP" : "OUT OF GOP")}");
        _phase = Phase.WaitPlaying;
    }

    void Finish()
    {
        _phase = Phase.Done;
        Stop();
        _window.Title = "Seek test done";
        var range = _deltas.Count == 0 ? "no landings" :
            $"min delta {_deltas.Min().TotalSeconds:+0.00;-0.00} s, max delta {_deltas.Max().TotalSeconds:+0.00;-0.00} s";
        AppLog.Info($"seek test summary: {_pass} within one GOP (<= {EarlyLimit.TotalSeconds:0} s before or <= {LateLimit.TotalSeconds:0.0} s after target), " +
            $"{_outOfGop} out of GOP, {_unresolved} unresolved of {Count}; progress: {_stalled} stalled, {_noBaseline} never playing; {range}");
    }

    static string Fmt(TimeSpan t) => t.ToString("hh':'mm':'ss'.'f");
}
