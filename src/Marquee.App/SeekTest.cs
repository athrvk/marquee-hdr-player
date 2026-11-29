using Marquee.Core.Playback;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Windows.Media.Playback;

namespace Marquee.App;

/// <summary>
/// Seek acceptance helper: 20 seeded-random seeks across the duration, 6 s apart, each logged with its target, where it
/// landed and whether playback progressed afterwards. The owner watches the monitor for the DV logo and A/V sync.
/// Only created with <c>--seek-test</c>.
/// </summary>
sealed class SeekTest
{
    public static readonly TimeSpan MinDuration = TimeSpan.FromSeconds(30);

    const int Seed = 20260;
    const int Count = 20;
    const int TicksPerSeek = 6;                         // 1 s ticks: seek, land at +1 s, progress check at +5 s
    static readonly TimeSpan Tail = TimeSpan.FromSeconds(10);
    static readonly TimeSpan EarlyLimit = TimeSpan.FromSeconds(4);    // "within a GOP": at most 4 s before the target...
    static readonly TimeSpan LateLimit = TimeSpan.FromSeconds(0.5);   // ...or 0.5 s after it

    readonly Window _window;
    readonly MediaPlayer _player;
    readonly PlaybackStatus _status;
    readonly DispatcherQueueTimer _timer;
    readonly TimeSpan[] _targets = new TimeSpan[Count];
    readonly List<TimeSpan> _deltas = [];
    readonly System.Diagnostics.Stopwatch _sinceSeek = new();
    int _tick = -1;
    TimeSpan _landed;

    public SeekTest(Window window, MediaPlayer player, DispatcherQueue queue, TimeSpan duration, PlaybackStatus status)
    {
        _window = window;
        _player = player;
        _status = status;
        var rng = new Random(Seed);
        var span = (duration - Tail).TotalSeconds;
        for (var i = 0; i < Count; i++) _targets[i] = TimeSpan.FromSeconds(rng.NextDouble() * span);
        AppLog.Info($"seek test: seed={Seed} count={Count} duration={duration:hh':'mm':'ss}");

        _timer = queue.CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(1);
        _timer.IsRepeating = true;
        _timer.Tick += (_, _) => Step();
    }

    public void Start() => _timer.Start();

    public void Stop() => _timer.Stop();

    void Step()
    {
        _tick++;
        var n = _tick / TicksPerSeek;
        var phase = _tick % TicksPerSeek;
        try
        {
            if (n >= Count)
            {
                Finish();
                return;
            }
            var session = _player.PlaybackSession;
            if (phase == 0)
            {
                _window.Title = $"Seek test {n + 1}/{Count}";
                _status.OnSeek();
                _sinceSeek.Restart();
                session.Position = _targets[n];
                AppLog.Info($"seek {n + 1}/{Count}: target={Fmt(_targets[n])}");
            }
            else if (phase == 1)
            {
                // The position ~1 s after the seek includes the playback since it; subtract that to estimate the landing.
                var pos = session.Position;
                var landed = pos - _sinceSeek.Elapsed;
                _landed = pos;
                var delta = landed - _targets[n];
                _deltas.Add(delta);
                AppLog.Info($"seek {n + 1}/{Count}: pos@+{_sinceSeek.Elapsed.TotalSeconds:0.0}s={Fmt(pos)} landed~{Fmt(landed)} delta={delta.TotalSeconds:+0.0;-0.0} s state={session.PlaybackState}");
            }
            else if (phase == 5)
            {
                var advanced = session.Position - _landed;
                AppLog.Info($"seek {n + 1}/{Count}: progress +{advanced.TotalSeconds:0.0} s over the last {_sinceSeek.Elapsed.TotalSeconds - 1:0.0} s" +
                    (advanced < TimeSpan.FromSeconds(2) ? " STALLED?" : ""));
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn($"seek test step failed: {ex.Message}");
        }
    }

    void Finish()
    {
        _timer.Stop();
        _window.Title = "Seek test done";
        if (_deltas.Count == 0)
        {
            AppLog.Warn("seek test done: no landings recorded");
            return;
        }
        var within = _deltas.Count(d => d >= -EarlyLimit && d <= LateLimit);
        var min = _deltas.Min();
        var max = _deltas.Max();
        AppLog.Info($"seek test summary: {within}/{_deltas.Count} within one GOP (<= {EarlyLimit.TotalSeconds:0} s before or <= {LateLimit.TotalSeconds:0.0} s after target), " +
            $"min delta {min.TotalSeconds:+0.0;-0.0} s, max delta {max.TotalSeconds:+0.0;-0.0} s");
    }

    static string Fmt(TimeSpan t) => t.ToString("hh':'mm':'ss'.'f");
}
