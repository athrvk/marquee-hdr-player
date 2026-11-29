using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;

namespace DvSpike;

public sealed partial class MainWindow : Window
{
    readonly SpikeOptions _options;
    readonly string? _source;
    readonly MediaPlayer _player = new();
    DispatcherQueueTimer? _timer;
    Microsoft.Graphics.Display.DisplayInformation? _display;
    string _displaySummary = "display ?";

    // Stall detection: position frozen while the session claims Playing/Buffering.
    TimeSpan _lastPos;
    int _frozenTicks, _ticks;
    DateTime? _stallStart;

    internal MainWindow(SpikeOptions options)
    {
        InitializeComponent();
        _options = options;
        _source = options.Source;
        bool fullscreen = options.Fullscreen;
        Title = "DV spike";
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1600, 900));
        Player.SetMediaPlayer(_player);
        Player.DoubleTapped += (_, _) => ToggleFullscreen();
        Closed += (_, _) => { Log.Info("window closed"); _timer?.Stop(); _player.Dispose(); };
        if (fullscreen) ToggleFullscreen();
        _ = StartAsync();
    }

    async Task StartAsync()
    {
        try
        {
            Probe.LogEnvironment();
            await Probe.LogCodecsAsync();
            var audioDevice = await Probe.LogAudioEndpointAsync(_options.AudioDevice);
            if (_options.AudioDevice is not null && audioDevice is null)
            {
                // A listening test on the wrong output is worse than no test.
                Log.Error($"requested audio device '{_options.AudioDevice}' not present; refusing to play");
                Title = $"DV spike: '{_options.AudioDevice}' not connected, not playing";
                return;
            }
            if (audioDevice is not null)
            {
                _player.AudioDevice = audioDevice;
                Log.Info($"MediaPlayer.AudioDevice = {audioDevice.Name}");
            }
            InitDisplay();
            Probe.LogNewMediaModules("before open");

            if (string.IsNullOrWhiteSpace(_source))
            {
                Log.Error("no source. usage: DvSpike.exe <file path or http url> [--fullscreen]");
                Title = "DV spike: no source given";
                return;
            }

            for (int s = _options.DelaySeconds; s > 0; s--)
            {
                Title = $"DV spike | opening in {s}s, watch the monitor";
                await Task.Delay(1000);
            }

            Log.Section("open");
            Log.Info($"source={_source}");
            if (_options.UseFFmpeg)
            {
                var ffItem = await FFmpegSpike.CreateAsync(_options);
                ffItem.VideoTracksChanged += (s, _) => Probe.LogVideoTracks(s);
                ffItem.AudioTracksChanged += (s, _) => Probe.LogAudioTracks(s);
                HookPlayer();
                _player.AudioCategory = MediaPlayerAudioCategory.Movie;
                _player.Source = ffItem;
                _player.Play();
                StartTimer();
                return;
            }

            MediaSource src;
            if (_options.UseMss)
                src = await MssSpike.CreateAsync(_options);
            else if (Uri.TryCreate(_source, UriKind.Absolute, out var uri) && (uri.Scheme == "http" || uri.Scheme == "https"))
                src = MediaSource.CreateFromUri(uri);
            else
                src = MediaSource.CreateFromStorageFile(await StorageFile.GetFileFromPathAsync(Path.GetFullPath(_source)));

            src.OpenOperationCompleted += (_, e) =>
                Log.Info(e.Error is null ? "source open completed ok"
                    : $"source open FAILED hr=0x{e.Error.ExtendedError?.HResult:X8} {e.Error.ExtendedError?.Message}");

            var item = new MediaPlaybackItem(src);
            item.VideoTracksChanged += (s, _) => Probe.LogVideoTracks(s);
            item.AudioTracksChanged += (s, _) => Probe.LogAudioTracks(s);

            HookPlayer();
            _player.AudioCategory = MediaPlayerAudioCategory.Movie;
            _player.Source = item;
            _player.Play();
            StartTimer();
        }
        catch (Exception ex) { Log.Error($"start failed hr=0x{ex.HResult:X8} {ex}"); }
    }

    void HookPlayer()
    {
        _player.MediaOpened += (s, _) =>
        {
            var ps = s.PlaybackSession;
            Log.Section("media opened");
            Log.Info($"natural={ps.NaturalVideoWidth}x{ps.NaturalVideoHeight} duration={ps.NaturalDuration} canSeek={ps.CanSeek}");
            if (s.Source is MediaPlaybackItem it) { Probe.LogVideoTracks(it); Probe.LogAudioTracks(it); }
            Probe.LogNewMediaModules("after open");
        };
        _player.MediaFailed += (_, e) =>
            Log.Error($"media FAILED error={e.Error} hr=0x{e.ExtendedErrorCode?.HResult:X8} msg={e.ErrorMessage}");
        _player.MediaEnded += (_, _) => Log.Info("media ended");

        var session = _player.PlaybackSession;
        session.PlaybackStateChanged += (s, _) => Log.Info($"state={s.PlaybackState} pos={s.Position:hh\\:mm\\:ss\\.f}");
        session.BufferingStarted += (s, _) => Log.Warn($"buffering started pos={s.Position:hh\\:mm\\:ss\\.f}");
        session.BufferingEnded += (s, _) => Log.Info($"buffering ended pos={s.Position:hh\\:mm\\:ss\\.f}");
        session.NaturalVideoSizeChanged += (s, _) => Log.Info($"natural size {s.NaturalVideoWidth}x{s.NaturalVideoHeight}");
        session.SeekCompleted += (s, _) => Log.Info($"seek completed pos={s.Position:hh\\:mm\\:ss\\.f}");
    }

    void InitDisplay()
    {
        try
        {
            // Polled from the UI timer; the AdvancedColorInfoChanged event crashed the process (stowed E_NOINTERFACE).
            _display = Microsoft.Graphics.Display.DisplayInformation.CreateForWindowId(AppWindow.Id);
            LogDisplay("initial");
        }
        catch (Exception ex) { Log.Warn($"display info unavailable: 0x{ex.HResult:X8} {ex.Message}"); }
    }

    void LogDisplay(string why)
    {
        if (_display is null) return;
        try
        {
            var ac = _display.GetAdvancedColorInfo();
            var summary = $"{ac.CurrentAdvancedColorKind} {ac.MaxLuminanceInNits:F0}/{ac.SdrWhiteLevelInNits:F0}nits";
            if (why == "poll" && summary == _displaySummary) return;
            _displaySummary = summary;
            Log.Info($"display ({why}): kind={ac.CurrentAdvancedColorKind} maxNits={ac.MaxLuminanceInNits} " +
                     $"maxFullFrameNits={ac.MaxAverageFullFrameLuminanceInNits} sdrWhite={ac.SdrWhiteLevelInNits}");
        }
        catch (Exception ex) { Log.Warn($"display read failed: {ex.Message}"); }
    }

    void StartTimer()
    {
        _timer = DispatcherQueue.CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(1);
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
    }

    void Tick()
    {
        try { TickCore(); }
        catch (Exception ex) { Log.Error($"tick failed hr=0x{ex.HResult:X8} {ex.Message}"); }
    }

    void TickCore()
    {
        LogDisplay("poll");
        var ps = _player.PlaybackSession;
        var pos = ps.Position;
        var state = ps.PlaybackState;
        _ticks++;

        bool shouldMove = state is MediaPlaybackState.Playing or MediaPlaybackState.Buffering;
        if (shouldMove && pos == _lastPos)
        {
            if (++_frozenTicks == 3)
            {
                _stallStart = DateTime.Now.AddSeconds(-3);
                Log.Warn($"STALL position frozen at {pos:hh\\:mm\\:ss\\.f} state={state} buffering={Buffering(ps)} download={Download(ps)}");
            }
        }
        else
        {
            if (_stallStart is { } t) Log.Info($"stall recovered after {(DateTime.Now - t).TotalSeconds:F0}s at {pos:hh\\:mm\\:ss\\.f}");
            _stallStart = null;
            _frozenTicks = 0;
        }
        _lastPos = pos;

        if (_ticks % 10 == 0)
            Log.Info($"tick pos={pos:hh\\:mm\\:ss} state={state} buffering={Buffering(ps)} download={Download(ps)}");
        if (_ticks % 5 == 0) Probe.LogNewMediaModules($"t+{_ticks}s");

        Title = $"DV spike | {state} {pos:hh\\:mm\\:ss} | {_displaySummary}";
    }

    // Buffering/DownloadProgress throw E_NOINTERFACE once the MF network source is open; never let them kill a tick.
    static string Download(MediaPlaybackSession ps) => Safe(() => ps.DownloadProgress);
    static string Buffering(MediaPlaybackSession ps) => Safe(() => ps.BufferingProgress);
    static string Safe(Func<double> read)
    {
        try { return read().ToString("P0"); } catch { return "n/a"; }
    }

    void ToggleFullscreen()
    {
        var kind = AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen
            ? AppWindowPresenterKind.Default : AppWindowPresenterKind.FullScreen;
        AppWindow.SetPresenter(kind);
        Log.Info($"presenter={kind}");
    }
}
