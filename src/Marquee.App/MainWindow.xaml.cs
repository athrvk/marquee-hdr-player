using System.Diagnostics;
using System.Globalization;
using Marquee.Core;
using Marquee.Core.Demux;
using Marquee.Core.Display;
using Marquee.Core.IO;
using Marquee.Core.Playback;
using Marquee.Core.Subtitles;
using Marquee.Core.Tracks;
using Marquee.Core.Video;
using Microsoft.Graphics.Display;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Windows.Media.Core;
using Windows.Media.Playback;
using AudioTrack = Marquee.Core.Tracks.AudioTrack;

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
    readonly SubtitleOverlay _subtitleOverlay;
    readonly TrackPanel _panel;
    // Set (on the UI thread) the first time playback is Playing: audio picks are taken only from then on.
    bool _playedOnce;
    // Subtitles (M3). The router and the selection live on the UI thread; the cue handler runs on the pump thread.
    MediaPlaybackItem? _item;
    CueRouter? _cueRouter;
    TrackSelection? _selection;
    Action<SubtitleCue>? _cueHandler;
    int _cueCount;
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
        // Constructed after the status overlay and before the panel: its element sits between them in z-order.
        _subtitleOverlay = new SubtitleOverlay(Root, DispatcherQueue);
        _panel = new TrackPanel(Root);
        _panel.Picked += OnPanelPicked;
        _skips.AudioSwitchEnded += OnAudioSwitchHoldEnded;
        Player.Tapped += (_, _) => ClosePanel("a click outside it");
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
        if (_panel.IsOpen) ClosePanel("Esc");
        else ToggleFullscreen();
    }

    /// <summary>
    /// Space: pause while Playing, Buffering or Opening, otherwise play (Paused, None, after the end). It is the same
    /// <c>Play()</c> Windows' media controls end in, so a paused audio pick applies on it. Ignored (handled) before the media
    /// has opened and after teardown has started; it works with the panel open and leaves the panel alone.
    /// </summary>
    void OnPlayPause(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs e)
    {
        e.Handled = true;
        if (_closed || _source is null || _item is null) return;
        try
        {
            switch (_player.PlaybackSession.PlaybackState)
            {
                case MediaPlaybackState.Playing or MediaPlaybackState.Buffering or MediaPlaybackState.Opening:
                    AppLog.Info("key: space -> pause");
                    _player.Pause();
                    break;
                default:
                    AppLog.Info("key: space -> play");
                    _player.Play();
                    break;
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn($"key: space failed: {ex.Message}");
        }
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
        if (_panel.IsOpen) return; // the panel swallows ← / →
        if (_closed || _source is not { Mss.CanSeek: true }) return;
        try
        {
            var session = _player.PlaybackSession;
            if (_skips.Press(delta, session.Position, session.NaturalDuration) is { } target)
            {
                session.Position = target;
                AppLog.Info($"skip {delta.TotalSeconds:+0;-0} s -> {Fmt(target)}");
            }
            else if (_skips.AudioSwitchInFlight)
                AppLog.Info($"skip {delta.TotalSeconds:+0;-0} s queued behind the audio switch: then {(_skips.Queued is { } q ? Fmt(q) : "none")}");
            else if (_skips.InFlight is { } flying)
                AppLog.Info($"skip {delta.TotalSeconds:+0;-0} s queued: seek to {Fmt(flying)} in flight, then {(_skips.Queued is { } q ? Fmt(q) : "none")}");
        }
        catch (Exception ex)
        {
            AppLog.Warn($"skip failed: {ex.Message}");
            _skips.Release("setting the position failed");
        }
    }

    /// <summary>
    /// A seek landed (on the source's thread), a skip's or one of an audio switch's own seeks:
    /// <list type="bullet">
    /// <item>The current subtitle cues are cleared on the UI thread, so no stale line stays on screen; Media Foundation
    /// re-enters the cues active at the new start. The clear is queued here, synchronously: the source raises SeekLanded
    /// before it completes the seek's deferral, so the clear is queued before Media Foundation can resume and re-enter a cue.</item>
    /// <item>The queued skip, if any, is set on the UI thread. During an audio switch the coalescer ignores the landing (it
    /// is the switch's), and a queued skip waits for <see cref="OnAudioSwitched"/>.</item>
    /// </list>
    /// </summary>
    void OnSeekLanded(TimeSpan target, TimeSpan actual)
    {
        _ui.TryEnqueue(() =>
        {
            if (_closed || _cueRouter is not { } router) return;
            bool showing = router.Text is not null;
            router.ClearCurrent();
            AppLog.Info($"subtitles: current cues cleared, the seek landed at {Fmt(actual)}{(showing ? " (a line was showing)" : "")}");
        });
        if (_skips.OnLanded() is { } next) SetQueuedSkip(next, $"the previous one landed at {Fmt(actual)}");
    }

    /// <summary>Sets a skip the coalescer queued (from any thread; the position is set on the UI thread).</summary>
    void SetQueuedSkip(TimeSpan next, string why)
    {
        bool queued = DispatcherQueue.TryEnqueue(() =>
        {
            if (_closed) return;
            try
            {
                _player.PlaybackSession.Position = next;
                AppLog.Info($"skip: queued seek -> {Fmt(next)} ({why})");
            }
            catch (Exception ex)
            {
                AppLog.Warn($"skip: queued seek failed: {ex.Message}");
                _skips.Release("setting the queued position failed");
            }
        });
        if (!queued) _skips.Release("the window is closing");
    }

    /// <summary>
    /// An audio switch is in effect (on the source's thread, after the seek that swapped the lane landed): the skips stop
    /// holding (a skip queued during the switch is set now), and an open panel's audio rows are enabled again.
    /// </summary>
    void OnAudioSwitched(AudioTrack track)
    {
        var next = _skips.EndAudioSwitch();
        LogLater($"audio switched to stream {track.StreamIndex} ({track.Label})");
        if (next is { } target) SetQueuedSkip(target, "queued during the audio switch");
        _ui.TryEnqueue(RefreshPanel);
    }

    /// <summary>
    /// The switch hold ended without the switch (a release, or its timeout; any thread, possibly the UI thread inside a
    /// read of <see cref="SkipCoalescer.AudioSwitchInFlight"/>): an open panel's audio rows are refreshed, queued so it never
    /// re-enters a refresh in progress.
    /// </summary>
    void OnAudioSwitchHoldEnded() => _ui.TryEnqueue(RefreshPanel);

    // ---- The audio and subtitles panel (A) ----

    void OnTogglePanel(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs e)
    {
        e.Handled = true;
        if (_panel.IsOpen) ClosePanel("A");
        else OpenPanel();
    }

    void OnPanelUp(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs e) => PanelKey(e, () => _panel.Move(-1));

    void OnPanelDown(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs e) => PanelKey(e, () => _panel.Move(+1));

    void OnPanelEnter(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs e) => PanelKey(e, _panel.PickFocused);

    /// <summary>↑, ↓ and Enter act only while the panel is open; otherwise they are left alone.</summary>
    void PanelKey(KeyboardAcceleratorInvokedEventArgs e, Action action)
    {
        if (!_panel.IsOpen) return;
        e.Handled = true;
        RefreshPanel(); // the rows as of now: a switch hold that just timed out re-enables the audio rows
        action();
    }

    /// <summary>
    /// Audio picks are taken only once playback has started (MediaOpened, then the first Play), on a source that can seek,
    /// and not while a switch is in flight (Media Foundation's seeks for it have not all landed).
    /// </summary>
    bool CanSwitchAudio =>
        !_closed && _playedOnce && _source is { Mss.CanSeek: true } && _item is not null && !_skips.AudioSwitchInFlight;

    IReadOnlyList<PanelRow>? PanelRows() =>
        _source is { } source && _selection is { } selection ? PanelModel.Rows(source.Tracks, selection, CanSwitchAudio) : null;

    void OpenPanel()
    {
        if (_closed) return;
        if (PanelRows() is not { } rows)
        {
            AppLog.Info("panel: not opened, the source is not open yet");
            return;
        }
        _panel.Open(rows);
        AppLog.Info($"panel: opened, audio switchable={CanSwitchAudio}: " +
            string.Join(" | ", rows.Select(r => $"{r.Section} {r.Label}{(r.Ticked ? " [ticked]" : "")}{(r.Enabled ? "" : " (disabled)")}")));
    }

    void ClosePanel(string why)
    {
        if (!_panel.IsOpen) return;
        _panel.Close();
        AppLog.Info($"panel: closed ({why})");
    }

    void RefreshPanel()
    {
        if (_closed || !_panel.IsOpen || PanelRows() is not { } rows) return;
        _panel.Refresh(rows);
    }

    /// <summary>A pick (Enter or a click). Every pick closes the panel; picking the current choice does nothing else.</summary>
    void OnPanelPicked(PanelRow row)
    {
        if (_closed || _source is not { } source || _selection is not { } selection || _cueRouter is not { } router) return;
        ClosePanel("a pick");
        if (row.Ticked)
        {
            AppLog.Info($"panel: picked the current choice ({row.Section} {row.Label}), nothing to do");
            return;
        }
        if (row.Section == PanelModel.AudioSection && row.Choice is AudioTrack audio)
            PickAudio(source, selection, router, audio);
        else if (row.Section == PanelModel.SubtitlesSection && row.Enabled)
        {
            var subtitle = row.Choice as SubtitleTrack; // null: Off
            selection.PickSubtitle(subtitle);
            router.Show(subtitle?.StreamIndex);
            AppLog.Info($"panel: subtitles -> {subtitle?.Label ?? "off"}" +
                $"{(subtitle is null ? "" : $" (stream {subtitle.StreamIndex})")}");
        }
    }

    /// <summary>
    /// An audio pick, recipe (b) of the M3 spike: only <c>AudioTracks.SelectedIndex</c> is set (no re-seek); Media Foundation
    /// runs the seeks and the source swaps the lane. While paused the switch waits for Play; the tick moves at once. Then the
    /// subtitle rule re-runs (unless the user picked a subtitle), and its answer is shown at once.
    /// </summary>
    void PickAudio(MarqueeSource source, TrackSelection selection, CueRouter router, AudioTrack audio)
    {
        if (!CanSwitchAudio || _item is not { } item) return;
        int index;
        try { index = source.AudioDescriptorIndex(audio.StreamIndex); }
        catch (ArgumentException ex)
        {
            AppLog.Warn($"panel: audio {audio.Label} can't be selected: {ex.Message}");
            return;
        }
        // The coalescer holds before the selection is made, so every one of the switch's landings counts as the switch's.
        // Paused: Media Foundation runs the switch only at Play, so the hold's timeout starts at Play (SkipCoalescer.OnPlaying).
        _skips.BeginAudioSwitch(waitsForPlay: _player.PlaybackSession.PlaybackState == MediaPlaybackState.Paused);
        try
        {
            item.AudioTracks.SelectedIndex = index;
        }
        catch (Exception ex)
        {
            AppLog.Warn($"panel: selecting audio descriptor {index} failed: 0x{ex.HResult:X8} {ex.Message}");
            _skips.Release("selecting the audio track failed");
            return;
        }
        var subtitle = selection.PickAudio(audio);
        router.Show(subtitle?.StreamIndex);
        AppLog.Info($"panel: audio -> {audio.Label} (stream {audio.StreamIndex}, descriptor {index}, " +
            $"state {_player.PlaybackSession.PlaybackState}); subtitles -> {subtitle?.Label ?? "off"}" +
            $"{(selection.SubtitleExplicit ? " (the user's pick sticks)" : " (the rule)")}");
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
            // The subtitle cue tracks are made, and the cues subscribed, on the same worker (see OpenOnWorker).
            var (source, item, cueHandler) = await Task.Run(() => OpenOnWorker(launch.Source, env));
            if (_closed)
            {
                source.Dispose();
                return;
            }
            _source = source;
            _item = item;
            _cueHandler = cueHandler;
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
            source.AudioSwitched += OnAudioSwitched;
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

            // The initial subtitle pick (the panel switches it with CueRouter.Show).
            _selection = new TrackSelection(source.Tracks, env.PreferredLanguage, source.SelectedAudio);
            _cueRouter = new CueRouter(source.Tracks.Subtitles);
            if (launch.OverlayCheck)
            {
                // The overlay check ties a DV dropout to exactly one overlay kind: real subtitles stay off for the whole run.
                // The overlay is never wired to the router, so a later Show (the panel) can't draw them either.
                _cueRouter.Show(null);
                AppLog.Info($"subtitles: text tracks={source.Tracks.Subtitles.Count} image tracks={source.Tracks.ImageSubtitleCount} " +
                    $"off (overlay check; the pick would be {_selection.Subtitle?.Label ?? "off"})");
            }
            else
            {
                _cueRouter.TextChanged += _subtitleOverlay.Show;
                _cueRouter.Show(_selection.Subtitle?.StreamIndex);
                AppLog.Info($"subtitles: text tracks={source.Tracks.Subtitles.Count} image tracks={source.Tracks.ImageSubtitleCount} " +
                    $"initial={_selection.Subtitle?.Label ?? "off"} (audio {source.SelectedAudio?.Label ?? "none"})");
            }

            // Auto-HDR: the display must be in HDR before the video opens, or Dolby Vision never engages.
            await PrepareDisplayAsync(HdrContent.IsHdr(source.Video, env.DolbyVisionInstalled));
            if (_closed) return;

            HookPlayer();
            _player.AudioCategory = MediaPlayerAudioCategory.Movie;
            // No audio track is selected here: the ranked track is the first descriptor, so it plays without a switch.
            _player.Source = item;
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

    /// <summary>
    /// On a worker (MTA) thread: opens the source, builds the media source with one subtitle track per text subtitle track
    /// (app-presented once opened), then the playback item, then subscribes to the cues. That is the order, and the kind of
    /// thread, the M3 spike proved: tracks added to <c>ExternalTimedMetadataTracks</c> before the item is built, and
    /// <c>AddCue</c> from MTA threads other than the creating one. Tracks created on the UI (STA) thread instead could make
    /// <c>AddCue</c> marshal to the UI thread from the pump while it holds the source's cue lock. The cues raised so far are
    /// replayed to the handler here, on this thread; later ones come on the pump thread.
    /// </summary>
    (MarqueeSource Source, MediaPlaybackItem Item, Action<SubtitleCue> CueHandler) OpenOnWorker(string location, PlaybackEnvironment env)
    {
        var source = MarqueeSource.Open(CreateByteSource(location), env);
        try
        {
            var media = MediaSource.CreateFromMediaStreamSource(source.Mss);
            var tracks = new Dictionary<int, TimedMetadataTrack>();
            foreach (var sub in source.Tracks.Subtitles)
            {
                var track = new TimedMetadataTrack(
                    sub.StreamIndex.ToString(CultureInfo.InvariantCulture), LanguageTag.Primary(sub.Language) ?? "und", TimedMetadataKind.Subtitle)
                {
                    Label = sub.Label,
                };
                int stream = sub.StreamIndex;
                track.CueEntered += (_, e) => OnCueEntered(stream, e.Cue);
                track.CueExited += (_, e) => OnCueExited(stream, e.Cue);
                media.ExternalTimedMetadataTracks.Add(track);
                tracks.Add(stream, track);
            }
            var item = new MediaPlaybackItem(media);
            Action<SubtitleCue> handler = cue => AddCue(tracks, cue);
            source.SubtitleCueReady += handler;
            return (source, item, handler);
        }
        catch
        {
            source.Dispose();
            throw;
        }
    }

    /// <summary>
    /// A cue from the source, on the pump thread (or the subscribing worker, for the replay), under the source's cue lock: it
    /// must be quick and do no file I/O (its log lines are queued to the UI thread). A cue that began before the 0-based origin
    /// is shown from 0, or dropped when it ended by then.
    /// </summary>
    void AddCue(IReadOnlyDictionary<int, TimedMetadataTrack> tracks, SubtitleCue raw)
    {
        if (CueRouter.ClampToOrigin(raw) is not { } cue)
        {
            LogLater($"subtitle cue dropped: stream {raw.StreamIndex} ended before the start ({raw.Start.TotalSeconds:0.###} s +{raw.Duration.TotalSeconds:0.###} s)");
            return;
        }
        if (!tracks.TryGetValue(cue.StreamIndex, out var track)) return;
        var id = $"{cue.StreamIndex}:{cue.Start.Ticks}:{Interlocked.Increment(ref _cueCount)}{(cue.OpenEnded ? OpenEndedMark : "")}";
        try
        {
            var timed = new TimedTextCue { Id = id, StartTime = cue.Start, Duration = cue.Duration };
            foreach (var line in cue.Text.Split('\n')) timed.Lines.Add(new TimedTextLine { Text = line });
            track.AddCue(timed);
            LogLater($"subtitle cue added: {id} ({cue.Start.TotalSeconds:0.###} s +{cue.Duration.TotalSeconds:0.###} s)");
        }
        catch (Exception ex)
        {
            LogLater($"subtitle cue {id} not added: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>Ends the id of a cue that came without a duration (the next cue on its track replaces it, see <see cref="CueRouter.Enter"/>).</summary>
    const string OpenEndedMark = ":open";

    /// <summary>On a Media Foundation thread: reads the cue here, then hands plain values to the UI thread (never waits for it).</summary>
    void OnCueEntered(int stream, IMediaCue cue)
    {
        var id = cue.Id;
        var text = cue is TimedTextCue timed ? string.Join("\n", timed.Lines.Select(l => l.Text)) : "";
        _ui.TryEnqueue(() =>
        {
            if (_closed || _cueRouter is not { } router) return;
            router.Enter(stream, id, text, replacedByNext: id.EndsWith(OpenEndedMark, StringComparison.Ordinal));
            AppLog.Info($"subtitle cue entered: {id}{(router.IsPresented(stream) ? " (shown)" : "")}");
        });
    }

    void OnCueExited(int stream, IMediaCue cue)
    {
        var id = cue.Id;
        _ui.TryEnqueue(() =>
        {
            if (_closed || _cueRouter is not { } router) return;
            router.Exit(stream, id);
            AppLog.Info($"subtitle cue exited: {id}");
        });
    }

    /// <summary>
    /// At MediaOpened (on a Media Foundation thread): every subtitle track becomes app-presented, so every track's cues enter
    /// and exit, and switching is only <see cref="CueRouter.Show"/>. The spike set the mode after MediaOpened.
    /// </summary>
    static void PresentSubtitleTracks(MediaPlaybackItem item)
    {
        try
        {
            var list = item.TimedMetadataTracks;
            for (uint i = 0; i < list.Count; i++)
                list.SetPresentationMode(i, TimedMetadataTrackPresentationMode.ApplicationPresented);
            var modes = Enumerable.Range(0, list.Count).Select(i => list.GetPresentationMode((uint)i));
            AppLog.Info($"subtitle tracks: {list.Count} presented by the app [{string.Join(", ", modes)}]");
        }
        catch (Exception ex)
        {
            AppLog.Warn($"subtitle tracks: setting the presentation mode failed: {ex.Message}");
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
            if (_item is { } item) PresentSubtitleTracks(item);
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
            if (s.PlaybackState == MediaPlaybackState.Playing)
            {
                _skips.OnPlaying(); // a switch picked while paused starts its timeout now
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (_closed || _playedOnce) return;
                    _playedOnce = true;
                    AppLog.Info("panel: playback has started, audio picks are taken from now on");
                    RefreshPanel();
                });
            }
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
        Teardown("panel shutdown", () =>
        {
            _panel.Picked -= OnPanelPicked;
            _skips.AudioSwitchEnded -= OnAudioSwitchHoldEnded;
            _panel.Shutdown();
        });
        Teardown("skips release", () =>
        {
            if (_source is not null)
            {
                _source.SeekLanded -= OnSeekLanded;
                _source.SeekFailed -= OnSeekFailed;
                _source.AudioSwitched -= OnAudioSwitched;
            }
            _skips.Release("window closed");
        });
        Teardown("status overlay close", () => _statusOverlay?.Close());
        Teardown("subtitles close", () =>
        {
            if (_source is not null && _cueHandler is not null) _source.SubtitleCueReady -= _cueHandler;
            if (_cueRouter is not null) _cueRouter.TextChanged -= _subtitleOverlay.Show;
            _subtitleOverlay.Close();
        });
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
