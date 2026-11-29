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
    readonly SkipCoalescer _skips = new(TimeProvider.System, msg => AppLog.Warn($"skip: {msg}"));
    readonly Microsoft.UI.Dispatching.DispatcherQueue _ui;
    DisplayTarget? _hdrTarget;
    bool? _contentIsHdr;
    bool _closed;

    internal MainWindow(LaunchArgs? launch, string? error, IHdrDisplay display, HdrSession hdr)
    {
        InitializeComponent();
        _ui = DispatcherQueue;
        _launch = launch;
        _display = display;
        _hdr = hdr;
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        Title = "Marquee";
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1600, 900));
        Player.SetMediaPlayer(_player);
        _statusOverlay = new StatusOverlay(Root, _status, DispatcherQueue, ShowError);
        // Changed can be raised under the source's starvation lock (on a Media Foundation thread): the file write is queued
        // to the UI thread, with the time it happened.
        _status.Changed += () => LogLater($"buffering line: {(_status.ShowBuffering ? "shown" : "hidden")}");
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

    void OnSkipBack(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs e) => Skip(-SkipCoalescer.Step, e);

    void OnSkipForward(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs e) => Skip(SkipCoalescer.Step, e);

    /// <summary>
    /// ← / →: skip by 10 s, only when the source can seek. While a seek is in flight (it can sit behind a network stall)
    /// a press only moves the queued target (SkipCoalescer); the queued seek is set when the in-flight one lands.
    /// </summary>
    void Skip(TimeSpan delta, KeyboardAcceleratorInvokedEventArgs e)
    {
        e.Handled = true;
        if (_closed || _source is not { Mss.CanSeek: true }) return;
        try
        {
            var session = _player.PlaybackSession;
            if (_skips.Press(delta, session.Position, session.NaturalDuration) is { } target)
            {
                session.Position = target;
                AppLog.Info($"skip {delta.TotalSeconds:+0;-0} s -> {Fmt(target)}");
            }
            else if (_skips.InFlight is { } flying)
                AppLog.Info($"skip {delta.TotalSeconds:+0;-0} s queued: seek to {Fmt(flying)} in flight, then {(_skips.Queued is { } q ? Fmt(q) : "none")}");
        }
        catch (Exception ex)
        {
            AppLog.Warn($"skip failed: {ex.Message}");
            _skips.Release("setting the position failed");
        }
    }

    /// <summary>A seek landed (on the source's thread): the queued skip, if any, is set on the UI thread.</summary>
    void OnSeekLanded(TimeSpan target, TimeSpan actual)
    {
        if (_skips.OnLanded() is not { } next) return;
        bool queued = DispatcherQueue.TryEnqueue(() =>
        {
            if (_closed) return;
            try
            {
                _player.PlaybackSession.Position = next;
                AppLog.Info($"skip: queued seek -> {Fmt(next)} (the previous one landed at {Fmt(actual)})");
            }
            catch (Exception ex)
            {
                AppLog.Warn($"skip: queued seek failed: {ex.Message}");
                _skips.Release("setting the queued position failed");
            }
        });
        if (!queued) _skips.Release("the window is closing");
    }

    /// <summary>A seek's start request failed (no landing will come): ← / → start afresh instead of waiting out the timeout.</summary>
    void OnSeekFailed(TimeSpan requested) => _skips.Release($"the start request for {Fmt(requested)} failed");

    static string Fmt(TimeSpan t) => t.ToString(@"hh\:mm\:ss\.f");

    /// <summary>Logs from a thread that must not do file I/O (it holds a lock): queued to the UI thread, stamped now.</summary>
    void LogLater(string message)
    {
        var at = DateTime.Now;
        try { _ui.TryEnqueue(() => AppLog.Info($"{message} (at {at:HH:mm:ss.fff})")); }
        catch { /* diagnostics only */ }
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
                _status.OnStarvation(s);
                // Raised under the source's starvation lock on a Media Foundation thread: no file I/O here.
                LogLater($"starvation: {(s ? "on" : "off")}");
            }; // a sample request waiting on the pump or a seek in progress; the 1 s rule is in the model
            source.SeekLanded += OnSeekLanded;
            source.SeekFailed += OnSeekFailed;
            _status.OnStarvation(source.IsStarved);
            source.Ended += (reason, detail) =>
            {
                if (reason == EndReason.SourceFailed)
                {
                    AppLog.Error($"source failed: {detail}"); // raw detail: log only
                    _skips.Release("the source failed");
                }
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
                    _seekTest = new SeekTest(this, _player, _source!, DispatcherQueue, duration);
                    _seekTest.Start();
                });
            }
            else if (_launch is { SeekTest: true })
                AppLog.Warn("seek test: not started (source can't seek or is too short)");
        };
        _player.MediaFailed += (_, e) =>
        {
            _seekTest?.Abort("MediaFailed");
            _skips.Release("MediaFailed");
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
        Teardown("skips release", () =>
        {
            if (_source is not null)
            {
                _source.SeekLanded -= OnSeekLanded;
                _source.SeekFailed -= OnSeekFailed;
            }
            _skips.Release("window closed");
        });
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
