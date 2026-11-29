using Marquee.Core;
using Marquee.Core.Demux;
using Marquee.Core.IO;
using Marquee.Core.Playback;
using Marquee.Core.Video;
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
    MarqueeSource? _source;
    OverlayCheck? _overlayCheck;
    bool _closed;

    internal MainWindow(LaunchArgs? launch, string? error)
    {
        InitializeComponent();
        _launch = launch;
        Title = "Marquee";
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1600, 900));
        Player.SetMediaPlayer(_player);
        Player.DoubleTapped += (_, _) => ToggleFullscreen();
        Closed += OnClosed;
        ToggleFullscreen();

        if (error is not null) ShowError(error);
        else _ = StartAsync();
    }

    void OnEscape(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs e)
    {
        e.Handled = true;
        ToggleFullscreen();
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
            var env = await PlaybackEnvironment.DetectAsync();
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
            AppLog.Info($"streams: video={Describe(source.Video)} audio={Describe(source.Audio)}");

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

    static IByteSource CreateByteSource(string source) =>
        Uri.TryCreate(source, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            ? new ReadAheadSource(new ResilientHttpSource(uri, ResilienceOptions.Default), ResilienceOptions.Default.ReadAheadBytes)
            : new FileByteSource(Path.GetFullPath(source));

    static string Describe(StreamInfo? s) => s is null ? "none" : s.CodecName;

    void HookPlayer()
    {
        // Don't read BufferingProgress/DownloadProgress: they can throw E_NOINTERFACE.
        _player.MediaOpened += (s, _) =>
        {
            var ps = s.PlaybackSession;
            AppLog.Info($"MediaOpened natural={ps.NaturalVideoWidth}x{ps.NaturalVideoHeight} duration={ps.NaturalDuration} canSeek={ps.CanSeek}");
        };
        _player.MediaFailed += (_, e) =>
        {
            AppLog.Error($"MediaFailed error={e.Error} hr=0x{e.ExtendedErrorCode?.HResult:X8} msg={e.ErrorMessage}");
            DispatcherQueue.TryEnqueue(() => ShowError($"Playback failed: {e.ErrorMessage}"));
        };
        _player.MediaEnded += (_, _) => AppLog.Info("MediaEnded");
        var session = _player.PlaybackSession;
        session.PlaybackStateChanged += (s, _) => AppLog.Info($"state={s.PlaybackState} pos={s.Position:hh\\:mm\\:ss\\.f}");
        session.BufferingStarted += (s, _) => AppLog.Warn($"buffering started pos={s.Position:hh\\:mm\\:ss\\.f}");
        session.BufferingEnded += (s, _) => AppLog.Info($"buffering ended pos={s.Position:hh\\:mm\\:ss\\.f}");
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
        _overlayCheck?.Stop();
        AppLog.Info("window closed");
        _player.Dispose();
        _source?.Dispose();
    }
}
