using System.Diagnostics;
using Marquee.Core;
using Marquee.Core.Demux;
using Marquee.Core.Display;
using Marquee.Core.IO;
using Marquee.Core.Playback;
using Marquee.Core.Video;
using Microsoft.Graphics.Display;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace Marquee.App;

public sealed partial class MainWindow : Window
{
    readonly LaunchArgs? _launch;
    readonly MediaPlayer _player = new();
    readonly IHdrDisplay _display;
    readonly HdrSession _hdr;
    readonly IntPtr _hwnd;
    MarqueeSource? _source;
    OverlayCheck? _overlayCheck;
    SeekTest? _seekTest;
    readonly PlaybackStatus _status = new(TimeProvider.System);
    StatusOverlay? _statusOverlay;
    readonly Stopwatch _seekClock = Stopwatch.StartNew();
    TimeSpan _lastSeekTarget;
    TimeSpan? _lastSeek;
    DisplayTarget? _hdrTarget;
    bool? _contentIsHdr;
    bool _closed;

    internal MainWindow(LaunchArgs? launch, string? error, IHdrDisplay display, HdrSession hdr)
    {
        InitializeComponent();
        _launch = launch;
        _display = display;
        _hdr = hdr;
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        Title = "Marquee";
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1600, 900));
        Player.SetMediaPlayer(_player);
        _statusOverlay = new StatusOverlay(Root, _status, DispatcherQueue, ShowError);
        _status.Changed += () => AppLog.Info($"buffering line: {(_status.ShowBuffering ? "shown" : "hidden")}");
        Player.DoubleTapped += (_, _) => ToggleFullscreen();
        Closed += OnClosed;
        AppWindow.Changed += OnAppWindowChanged;
        ToggleFullscreen();

        if (error is not null) ShowError(error);
        else _ = StartAsync();
    }

    void OnEscape(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs e)
    {
        e.Handled = true;
        ToggleFullscreen();
    }

    void OnSkipBack(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs e) => Skip(-SkipPlanner.Step, e);

    void OnSkipForward(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs e) => Skip(SkipPlanner.Step, e);


    /// <summary>← / →: skip by 10 s (SkipPlanner). Only when the source can seek.</summary>
    void Skip(TimeSpan delta, KeyboardAcceleratorInvokedEventArgs e)
    {
        e.Handled = true;
        if (_closed || _source is not { Mss.CanSeek: true }) return;
        try
        {
            var session = _player.PlaybackSession;
            var now = _seekClock.Elapsed;
            var age = _lastSeek is { } last ? now - last : TimeSpan.Zero;
            if (SkipPlanner.Next(session.Position, delta, session.NaturalDuration, _lastSeek is null ? null : _lastSeekTarget, age) is not { } target) return;
            _lastSeekTarget = target;
            _lastSeek = now;
            _status.OnSeek();
            session.Position = target;
            AppLog.Info($"skip {delta.TotalSeconds:+0;-0} s -> {target:hh\\:mm\\:ss\\.f}");
        }
        catch (Exception ex)
        {
            AppLog.Warn($"skip failed: {ex.Message}");
        }
    }

    void ToggleFullscreen() =>
        AppWindow.SetPresenter(AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen
            ? AppWindowPresenterKind.Default
            : AppWindowPresenterKind.FullScreen);

    async Task StartAsync()
    {
        var launch = _launch!;
        try
        {
            AppLog.Info($"opening (overlayCheck={launch.OverlayCheck})");
            var env = await PlaybackEnvironment.DetectAsync(msg => AppLog.Warn($"environment: {msg}"));
            AppLog.Info($"environment: dolbyVisionInstalled={env.DolbyVisionInstalled} dolbyDecoderPresent={env.DolbyDecoderPresent}");

            // Opening reads the container synchronously (a network source can block for a long time): keep it off the UI thread.
            var source = await Task.Run(() => MarqueeSource.Open(CreateByteSource(launch.Source), env));
            if (_closed)
            {
                source.Dispose();
                return;
            }
            _source = source;
            source.Log += msg => AppLog.Info($"core: {msg}");
            source.SourceStateChanged += _status.OnSourceState;
            source.StarvationChanged += s =>
            {
                AppLog.Info($"starvation: {(s ? "on" : "off")}");
                _status.OnStarvation(s);
            }; // a sample request waiting on the pump; the 1 s rule is in the model
            _status.OnStarvation(source.IsStarved);
            source.Ended += (reason, detail) =>
            {
                if (reason == EndReason.SourceFailed) AppLog.Error($"source failed: {detail}"); // raw detail: log only
                _status.OnEnded(reason, detail);
            };
            // Both can have happened before we subscribed: they are not replayed.
            _status.OnSourceState(source.SourceState);
            if (source.EndedWith is { } ended) _status.OnEnded(ended, source.EndDetail);
            AppLog.Info($"streams: video={Describe(source.Video)} audio={Describe(source.Audio)}");

            // Auto-HDR: the display must be in HDR before the video opens, or Dolby Vision never engages.
            await PrepareDisplayAsync(HdrContent.IsHdr(source.Video, env.DolbyVisionInstalled));
            if (_closed) return;

            HookPlayer();
            _player.AudioCategory = MediaPlayerAudioCategory.Movie;
            _player.Source = MediaSource.CreateFromMediaStreamSource(source.Mss);
            _player.Play();
            if (launch.OverlayCheck)
            {
                _overlayCheck = new OverlayCheck(this, Root, _player, DispatcherQueue);
                _overlayCheck.Start();
            }
        }
        catch (Exception ex)
        {
            AppLog.Error($"start failed: {ex}");
            ShowError(ex switch
            {
                UnsupportedMediaException or SourceFailedException => ex.Message,
                _ => $"{ex.GetType().Name}: {ex.Message}",
            });
        }
    }

    async Task PrepareDisplayAsync(bool contentIsHdr)
    {
        _contentIsHdr = contentIsHdr;
        if (_display.TargetForWindow(_hwnd) is not { } t)
        {
            AppLog.Warn($"hdr: no display target for the window, setting left alone (contentIsHdr={contentIsHdr})");
            return;
        }
        _hdrTarget = t;
        AppLog.Info($"hdr: target={t} supported={_display.IsHdrSupported(t)} enabled={_display.IsHdrEnabled(t)} " +
            $"contentIsHdr={contentIsHdr} displayKind={CurrentColorKind()}");
        var stableId = _display.StableId(t);
        AppLog.Info($"hdr: stableId={stableId ?? "none"} resolvesBack={(stableId is null ? "n/a" : (_display.Resolve(stableId) == t).ToString())}");
        if (_hdr.PrepareFor(t, contentIsHdr)) await WaitForHdrAsync();
    }

    /// <summary>After a switch, give Windows up to 3 s to report the window's display as HDR.</summary>
    async Task WaitForHdrAsync()
    {
        try
        {
            var info = DisplayInformation.CreateForWindowId(AppWindow.Id);
            var clock = Stopwatch.StartNew();
            while (clock.Elapsed < TimeSpan.FromSeconds(3))
            {
                if (info.GetAdvancedColorInfo().CurrentAdvancedColorKind == DisplayAdvancedColorKind.HighDynamicRange)
                {
                    AppLog.Info($"hdr: display reports HDR after {clock.ElapsedMilliseconds} ms");
                    return;
                }
                await Task.Delay(100);
                if (_closed) return;
            }
            AppLog.Warn("hdr: display did not report HDR within 3 s, playing anyway");
        }
        catch (Exception ex)
        {
            AppLog.Warn($"hdr: waiting for HDR failed: {ex.Message}");
        }
    }

    string CurrentColorKind()
    {
        try { return DisplayInformation.CreateForWindowId(AppWindow.Id).GetAdvancedColorInfo().CurrentAdvancedColorKind.ToString(); }
        catch (Exception ex) { return $"unknown ({ex.Message})"; }
    }

    /// <summary>The window moved to another monitor: restore the old one, prepare the new one.</summary>
    void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs e)
    {
        if (_closed || !(e.DidPositionChange || e.DidSizeChange) || _contentIsHdr is not { } contentIsHdr) return;
        if (_display.TargetForWindow(_hwnd) is not { } t || t == _hdrTarget) return;
        _hdrTarget = t;
        _hdr.MoveTo(t, contentIsHdr);
    }

    static IByteSource CreateByteSource(string source)
    {
        if (!Uri.TryCreate(source, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return new FileByteSource(Path.GetFullPath(source));

        var http = new ResilientHttpSource(uri, ResilienceOptions.Default);
        // Raised on the read-ahead thread: AppLog is lock-protected, and the source swallows a throwing handler.
        http.StateChanged += state => AppLog.Info($"source: {Describe(state)}");
        return new ReadAheadSource(http, ResilienceOptions.Default.ReadAheadBytes);
    }

    static string Describe(SourceState state) => state switch
    {
        SourceState.Retrying r => $"retrying (attempt {r.Attempt}): {r.Reason}",
        SourceState.Failed f => $"gave up: {f.Reason}",
        SourceState.Streaming => "streaming again",
        _ => state.ToString(),
    };

    static string Describe(StreamInfo? s) => s is null ? "none" : s.CodecName;

    void HookPlayer()
    {
        // Don't read BufferingProgress/DownloadProgress: they can throw E_NOINTERFACE.
        _player.MediaOpened += (s, _) =>
        {
            var ps = s.PlaybackSession;
            AppLog.Info($"MediaOpened natural={ps.NaturalVideoWidth}x{ps.NaturalVideoHeight} duration={ps.NaturalDuration} canSeek={ps.CanSeek}");
            if (_launch is { SeekTest: true } && ps.CanSeek && ps.NaturalDuration > SeekTest.MinDuration)
            {
                var duration = ps.NaturalDuration;
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (_closed || _seekTest is not null) return;
                    _seekTest = new SeekTest(this, _player, _source!, DispatcherQueue, duration, _status);
                    _seekTest.Start();
                });
            }
            else if (_launch is { SeekTest: true })
                AppLog.Warn("seek test: not started (source can't seek or is too short)");
        };
        _player.MediaFailed += (_, e) =>
        {
            _seekTest?.Abort("MediaFailed");
            AppLog.Error($"MediaFailed error={e.Error} hr=0x{e.ExtendedErrorCode?.HResult:X8} msg={e.ErrorMessage}");
            // The raw HRESULT text stays in the log; a clean source error, if there is one, wins.
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_status.Error is null) ShowError("Playback failed");
            });
        };
        _player.MediaEnded += (_, _) =>
        {
            AppLog.Info("MediaEnded");
            _seekTest?.Abort("MediaEnded");
        };
        var session = _player.PlaybackSession;
        session.PlaybackStateChanged += (s, _) =>
        {
            AppLog.Info($"state={s.PlaybackState} pos={s.Position:hh\\:mm\\:ss\\.f}");
            _status.OnPaused(s.PlaybackState == MediaPlaybackState.Paused);
        };
        session.BufferingStarted += (s, _) =>
        {
            AppLog.Warn($"buffering started pos={s.Position:hh\\:mm\\:ss\\.f}");
            _status.OnBufferingStarted();
        };
        session.BufferingEnded += (s, _) =>
        {
            AppLog.Info($"buffering ended pos={s.Position:hh\\:mm\\:ss\\.f}");
            _status.OnBufferingEnded();
        };
    }

    void ShowError(string message)
    {
        Title = $"Marquee: {message}";
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    void OnClosed(object sender, WindowEventArgs args)
    {
        _closed = true;
        AppLog.Info("window closed");
        // Restore first, so a teardown that hangs or throws can't leave HDR on. Runs even when playback never started;
        // Dispose also blocks any later switch. Each step is guarded so one failure can't skip the rest.
        Teardown("hdr session dispose", _hdr.Dispose);
        Teardown("overlay check stop", () => _overlayCheck?.Stop());
        Teardown("seek test stop", () => _seekTest?.Stop());
        Teardown("status overlay close", () => _statusOverlay?.Close());
        Teardown("status dispose", _status.Dispose);
        // Unbind the player from the MediaPlayerElement before disposing it. Disposing a MediaPlayer the element still
        // holds leaves the window undestroyed (still visible, Closed already raised), so the process never exits.
        Teardown("player unbind", () => Player.SetMediaPlayer(null));
        Teardown("player dispose", _player.Dispose);
        Teardown("source dispose", () => _source?.Dispose());
    }

    static void Teardown(string what, Action step)
    {
        try
        {
            step();
            AppLog.Info($"teardown: {what} done");
        }
        catch (Exception ex)
        {
            AppLog.Error($"teardown: {what} failed: {ex}");
        }
    }
}
