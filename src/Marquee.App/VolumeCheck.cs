using System.Globalization;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Windows.Media.Playback;

namespace Marquee.App;

/// <summary>
/// Owner check that <see cref="MediaPlayer.Volume"/> and <see cref="MediaPlayer.IsMuted"/> act on the audio route in use
/// (compressed E-AC-3 to Windows, or FFmpeg PCM; the route of each track is in the log's "core: audio routes:" line). After
/// MediaOpened it cycles 6 s phases: 100%, 40%, 100%, muted, unmuted, then again. Each phase is logged and shown in the title,
/// like <see cref="OverlayCheck"/>. The owner listens. Only created with <c>--volume-check</c>; UI thread only.
/// </summary>
sealed class VolumeCheck
{
    static readonly TimeSpan PhaseLength = TimeSpan.FromSeconds(6);

    static readonly (string Name, double Volume, bool Muted)[] Phases =
    [
        ("100%", 1.0, false),
        ("40%", 0.4, false),
        ("100%", 1.0, false),
        ("muted", 1.0, true),
        ("unmuted", 1.0, false),
    ];

    readonly Window _window;
    readonly MediaPlayer _player;
    readonly DispatcherQueueTimer _timer;
    int _phase = -1;

    public VolumeCheck(Window window, MediaPlayer player, DispatcherQueue queue)
    {
        _window = window;
        _player = player;
        _timer = queue.CreateTimer();
        _timer.Interval = PhaseLength;
        _timer.IsRepeating = true;
        _timer.Tick += (_, _) => Advance();
    }

    public void Start()
    {
        if (_phase >= 0) return;
        Advance();
        _timer.Start();
    }

    public void Stop() => _timer.Stop();

    void Advance()
    {
        _phase = (_phase + 1) % Phases.Length;
        var (name, volume, muted) = Phases[_phase];
        string applied;
        try
        {
            _player.Volume = volume;
            _player.IsMuted = muted;
            applied = string.Create(CultureInfo.InvariantCulture, $"volume={_player.Volume:0.00} muted={_player.IsMuted}");
        }
        catch (Exception ex)
        {
            applied = $"setting it failed: {ex.Message}";
        }

        var title = $"Volume check — phase {_phase + 1}: {name}";
        _window.Title = title;
        AppLog.Info($"{title} ({applied})");
    }
}
