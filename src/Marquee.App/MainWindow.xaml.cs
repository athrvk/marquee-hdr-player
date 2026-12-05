using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Marquee.Core;
using Marquee.Core.AppData;
using Marquee.Core.Chapters;
using Marquee.Core.Demux;
using Marquee.Core.Display;
using Marquee.Core.Identity;
using Marquee.Core.Launch;
using Marquee.Core.Playback;
using Marquee.Core.Resume;
using Marquee.Core.Screen;
using Marquee.Core.Stats;
using Marquee.Core.Subtitles;
using Marquee.Core.Sync;
using Marquee.Core.Tracks;
using Microsoft.Graphics.Display;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.Storage.Pickers;
using AudioTrack = Marquee.Core.Tracks.AudioTrack;

namespace Marquee.App;

public sealed partial class MainWindow : Window
{
    // The current item's launch (set on the UI thread): the command line's, then each source a later launch hands over
    // (design M5 "Single instance"). Null only when the command line couldn't be read and nothing was handed over since.
    volatile LaunchArgs? _launch;
    // Latest wins (M5): every open (the first, a Retry, a replacement) takes a ticket; after each await, an open whose
    // ticket is no longer the latest disposes what it made and stops.
    readonly OpenTicket _tickets = new();
    // The current item has been set on the player by its first open (UI thread): a Retry from then on starts the new item
    // at the failure point (the pending-start path); before then, a Retry is the item's first open (auto-HDR included).
    bool _itemStarted;
    // App-wide services (paths, first-run state, registration, version), for the first-run card and the redirects.
    readonly AppServices _services;
    readonly MediaPlayer _player = new();
    readonly IHdrDisplay _display;
    readonly HdrSession _hdr;
    readonly IntPtr _hwnd;
    // The per-source part (source, item, cue tracks, router, selection, subscriptions); set on the UI thread once opened,
    // and replaced by Retry. Read from other threads only to tell whether a callback's pipeline is still the current one.
    volatile MediaPipeline? _pipeline;
    // Retry (M4): where it starts, the track choice it carries, whether an open is under way (UI thread), and its new item's
    // start until that item has opened (read at MediaOpened). The player is hooked (and auto-HDR prepared) once only.
    readonly RetryPoint _retryPoint = new();
    TrackCarry? _carry;
    bool _opening, _playerHooked;
    volatile PendingStart? _pendingStart;
    // The pipeline whose item is on the player (set just before the item is), so Media Foundation's failures are tied to it.
    volatile MediaPipeline? _onPlayer;
    OverlayCheck? _overlayCheck;
    SeekTest? _seekTest;
    VolumeCheck? _volumeCheck;
    readonly PlaybackStatus _status = new(TimeProvider.System);
    readonly StatusOverlay _statusOverlay;
    // The screen (M4): one model, rendered by the view on the UI thread. Errors reach the screen only through it.
    readonly ScreenModel _screen = new(TimeProvider.System);
    readonly ScreenView _view;
    // Keeps the display awake while playing (UI thread only: the execution state is per thread).
    readonly DisplayAwake _awake = new(new AwakeRequest(), AppLog.Info);
    int _awakeRefreshQueued;
    ScreenSaverGuard? _saverGuard;
    readonly VolumeKeys _volume;
    PlaybackEnvironment? _env;
    readonly SubtitleOverlay _subtitleOverlay;
    // The stream of the picture subtitle drawn now, for its "cleared" line; null while none is drawn (UI thread).
    int? _pictureStream;
    readonly TrackPanel _panel;
    // Set (on the UI thread) the first time playback is Playing: audio picks are taken only from then on.
    bool _playedOnce;
    readonly AudioCycle _audioCycle = new();
    readonly SkipCoalescer _skips = new(TimeProvider.System, msg => AppLog.Warn($"skip: {msg}"));
    readonly Microsoft.UI.Dispatching.DispatcherQueue _ui;
    /// <summary>The display auto-HDR last prepared; read and written only by the HDR work (<see cref="OnHdrWorker"/>).</summary>
    DisplayTarget? _hdrTarget;
    bool? _contentIsHdr;
    /// <summary>The window's monitor when auto-HDR last looked (UI thread): a move within it never queries the displays.</summary>
    IntPtr _hdrMonitor;
    /// <summary>The tail of the HDR work, in order on the thread pool (set on the UI thread only).</summary>
    Task _hdrWork = Task.CompletedTask;
    /// <summary>The one-time Dolby decoder hint was shown, or is known to be shown on this install (UI thread).</summary>
    bool _dolbyHintDone;
    volatile bool _closed;
    // M5: the ready screen (made only for a launch without a source) and the first-run card over it or over playback;
    // whether Marquee was the .m3u default when last checked (the card's ✓ on step 2).
    ReadyScreen? _ready;
    readonly FirstRunCard _firstRun;
    // The first-run card is open (UI thread). Whether it shows is the screen model's: an error card hides it until it clears.
    bool _firstRunOpen;
    bool _isM3uDefault;
    // M5, what's playing (design "Knowing what's playing"): the card's title once identified (UI thread; kept across a Retry,
    // the same media). The first open starts the title chain's local steps (_localName, never awaited by playback).
    // Closing cancels a lookup still running.
    TitleInfo? _title;
    readonly CancellationTokenSource _titleLookup = new();
    // The local-name task (the title chain's steps 1-2), started once, at the first open of the item (a Retry reuses it);
    // a completed null in the check modes, which never ask for it. Both the resume key and the title come from it.
    Task<string?>? _localName;
    // M5, resume (design "Resume"): one tracker per launched item (a replacement makes a new one), none in the check modes
    // (which never resume or save) or while nothing was given. Its playback reads ShownTimes (from the timer thread too)
    // only while it is the window's tracker; after close, the times read just before it.
    volatile ResumeTracker? _resume;
    volatile Tuple<TimeSpan, TimeSpan>? _closeTimes;
    // A resumed open's start seek has not landed yet: the tracker is told Playing only once it has (a pause or a close
    // before then must not save ~0:00 over the stored point). Guarded by _resumeGate with the player's Playing state.
    readonly object _resumeGate = new();
    bool _resumeLandPending, _isPlaying;
    // Completed at the item's first MediaOpened: the late identity's 30 s count from it (ResumeTracker.OnOpened). One per
    // item: a replacement completes the old one (a late-identity worker still waiting on it then finds its item gone).
    volatile TaskCompletionSource _firstOpened = new(TaskCreationOptions.RunContinuationsAsynchronously);
    int _openedOnce; // 1 once the item's first MediaOpened has told the tracker (Interlocked)
    // Counts the user's seeks (UI thread; read by the late-identity worker): one between the tracker's late answer and the
    // jump on the UI thread drops the jump.
    int _userSeeks;
    // M6 (design "Opening a file"): the item's last open failed in a way a Retry can't help (a file that can't be opened,
    // a dropped or picked playlist with nothing to play), so its error card has Close only. A replacement clears it (UI thread).
    // FailedBeforeOpenLine also sets it from a Media Foundation thread (MediaFailed): written and read there with Volatile.
    bool _noRetry;
    // M6, Up next (design "Up next"): the next episode in the current local file's folder, found off the open path at the
    // item's first open (UI thread; null while unknown, for a stream, or when none is clearly next). The scan's token: a
    // replacement (null) or a newer scan for the item drops a late answer. The current item's Cinemeta match, for the next
    // episode's name (set with _title). All three are per item: Replace resets them.
    NextUp? _next;
    object? _nextScan;
    CinemetaMatch? _match;
    // Windows' file picker is open (UI thread): a second Ctrl+O or Open file waits for it.
    bool _pickerOpen;
    // M6 (design "Media keys and the media flyout"): Windows' media keys and flyout, driven from the play intent (none in
    // the overlay check, which drives the player itself). A refresh from the screen model's Changed (any thread) is queued
    // once to the UI thread.
    readonly MediaControls? _media;
    int _mediaRefreshQueued;
    // The drag over the window holds a file Marquee opens (worked out at DragEnter; read by every DragOver; UI thread).
    bool _dragAccepted;
    // M7, stats for nerds (design "The panel"): the panel, its model (rows and the two 60-sample rings) and the 1 s timer,
    // which runs only while the panel shows (UI thread). The landed seeks of the current item (counted on the source's
    // thread, reset by Replace). Whether the user's own Windows HDR was on for the window's display when auto-HDR last
    // prepared it (on, and not this session's switch): written by the HDR work on the thread pool, read by the stats tick,
    // so the panel never queries the display on the UI thread (HdrUnknown until a prepare records it, or with no display
    // target; read through HdrUserOn). A failing tick is logged once.
    bool _statsFailing;
    readonly StatsPanel _stats;
    // OLED care (docs/design/oled-care.md): the black cover, the stats panel's fade and the overlay shift (UI thread).
    readonly OledView _oledView;
    bool _statsTextHeld;
    readonly StatsModel _statsModel = new(TimeProvider.System);
    readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _statsTimer;
    int _seeksLanded;
    const int HdrUnknown = -1, HdrUserOff = 0, HdrUserOnState = 1;
    int _hdrAlreadyOn = HdrUnknown;
    bool? HdrUserOn => Volatile.Read(ref _hdrAlreadyOn) switch { HdrUserOnState => true, HdrUserOff => false, _ => null };
    void RecordHdrUserOn(bool? on) => Volatile.Write(ref _hdrAlreadyOn, on is { } o ? (o ? HdrUserOnState : HdrUserOff) : HdrUnknown);
    // M7, the right-click menu (design "The menu"): rebuilt from ContextMenuModel each time it opens (UI thread). The last
    // press on the picture was a right (or pen barrel) press: its Tapped, should one come, is no click.
    readonly ContextMenu _menu;
    bool _rightPress;
    // The menu is open (written on the UI thread by the flyout's events; read by the screen's Changed from any thread).
    volatile bool _menuOpen;
    // The item the open menu was built for: a track pick is dropped once it is no longer current (UI thread).
    MediaPipeline? _menuPipeline;
#if DEBUG
    // MARQUEE_DEV_STATS: Copy debug info runs once, at the first MediaOpened (UI thread).
    bool _devCopyPending;
    // MARQUEE_DEV_PICTURES: the script's next step and the item it runs on (UI thread).
    DevPicturesStep _devPictures;
    MediaPipeline? _devPicturesPipeline;
#endif

    internal MainWindow(LaunchArgs? launch, string? error, IHdrDisplay display, HdrSession hdr, AppServices services)
    {
        InitializeComponent();
        _ui = DispatcherQueue;
        _services = services;
        _launch = launch;
        if (launch is { Source: not null } && !NoResume(launch)) _resume = NewTracker();
        _display = display;
        _hdr = hdr;
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        Title = "Marquee";
        SetWindowIcon();
        // The player's own media commands off before the window takes the system media controls (M6): Marquee drives
        // them from the play intent, so a held Play shows as Playing and the play/pause key pauses it.
        _player.CommandManager.IsEnabled = false;
        if (launch is not { OverlayCheck: true })
        {
            _media = new MediaControls(_hwnd, DispatcherQueue);
            _media.PlayPause += OnMediaKey;
            _media.Next += () => PlayNext("media key next");
        }
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1600, 900));
        Player.SetMediaPlayer(_player);
        // The screen's views come first (the card's dim goes on the root, directly above the picture; the views go in the
        // overlay layer), then the panel and the stats panel in the layer above them all. In the overlay check the view draws
        // nothing of its own: the check's phases are the only overlays.
        // A launch-argument error has nothing to reopen: its error card has no Retry, until a later launch hands a source over.
        _view = new ScreenView(Root, OverlayLayer, _screen, DispatcherQueue, live: launch is not { OverlayCheck: true }, ShownTimes, PausedChips,
            () => _title, UpNextLine, canRetry: () => _launch?.Source is not null && !Volatile.Read(ref _noRetry),
            chapterTitleAt: ChapterTitleAt, updateLine: FinishedUpdateLine);
        _subtitleOverlay = _view.Subtitles;
        _statusOverlay = new StatusOverlay(_status, _screen, DispatcherQueue, ShowPlaybackError);
        _panel = new TrackPanel(OverlayLayer);
        _panel.Picked += OnPanelPicked;
        _stats = new StatsPanel(OverlayLayer);
        _stats.CloseClicked += () => ToggleStats("[×]");
        _stats.LeftEdgeChanged += KeepTextLeftOfStats;
        // OLED care's applier: its cover goes on the root last, above the video, the dims and the overlay layer.
        _oledView = new OledView(Root, OverlayLayer, OverlayShift, _stats);
        _statsTimer = DispatcherQueue.CreateTimer();
        _statsTimer.Interval = TimeSpan.FromSeconds(1);
        _statsTimer.IsRepeating = true;
        _statsTimer.Tick += (_, _) => RenderStats();
        _skips.AudioSwitchEnded += OnAudioSwitchHoldEnded;
        InitSync();
        _volume = new VolumeKeys(new PlayerVolume(_player));
        _view.PanelButtonClicked += () => TogglePanel("the bar's button");
        _view.FullscreenButtonClicked += () =>
        {
            AppLog.Info("full screen: the bar's button");
            ToggleFullscreen();
        };
        _view.ChipClicked += chip => OpenPanel($"the {chip.Text} chip");
        _view.WatchAgainClicked += () => WatchAgain("the card's button");
        _view.PlayNextClicked += () => PlayNext("the card's button");
        _view.RetryClicked += () => Retry("the card's button");
        _view.ScrubCommitted += target => ScrubTo(target, "scrub");
        // The picture subtitles follow the bar as the subtitle line does (never the stats panel).
        _view.BarShownChanged += () => PlacePicture(forTheBar: true);
        _view.CloseClicked += () =>
        {
            AppLog.Info("card: Close");
            Close();
        };
        _view.ErrorShown += message =>
        {
            Title = $"Marquee: {message}";
            AppLog.Info($"error card: {message}");
        };
        // Made by the view (above the cards, below the panel); shown and hidden by the screen model.
        _firstRun = _view.FirstRun;
        _firstRun.DefaultAppsClicked += OpenDefaultApps;
        _firstRun.AutoHdrChanged += OnAutoHdrChanged;
        _firstRun.DoneClicked += () => CloseFirstRun(dismiss: true);
        _firstRun.NotNowClicked += () => CloseFirstRun(dismiss: false);
        // M10: the update card (made by the view, shown by the model), the offer lines and the calm-moment hooks.
        _updateCard = _view.Update;
        InitUpdate();
        Activated += OnWindowActivated;
        // The video layer takes the clicks on the picture and on the letterbox (the player inside it is scaled in a window).
        VideoHost.Tapped += OnPlayerTapped;
        VideoHost.DoubleTapped += OnPlayerDoubleTapped;
        // M7: a right-click (or press-and-hold) on the picture opens the menu; Shift+F10 and the Menu key are Root's
        // accelerators (nothing inside Root takes focus, so a ContextRequested would never come from the keyboard).
        _menu = new ContextMenu();
        _menu.Invoked += OnMenuInvoked;
        VideoHost.RightTapped += OnPlayerRightTapped;
        VideoHost.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnPlayerPointerPressed), handledEventsToo: true);
        // While it is open, a card it may not cover, or a new item, closes it (the screen's Changed comes from any thread).
        _menu.OpenChanged += open => _menuOpen = open;
        _screen.Changed += () =>
        {
            if (_menuOpen) _ui.TryEnqueue(CloseMenuIfCovered);
        };
        // OLED care: made before anything below can show the ready screen, open an item or show the stats panel.
        InitOled(launch);
        // M6: a video or a playlist dropped anywhere on the window opens (no drop overlay over the picture).
        Root.AllowDrop = true;
        Root.DragEnter += OnDragEnter;
        Root.DragOver += OnDragOver;
        Root.Drop += OnDrop;
        // The player has the monitor's size; the window's size only changes how it is scaled (SizeVideoToMonitor, PlaceVideo).
        VideoHost.SizeChanged += (_, _) => PlaceVideo();
        Root.Loaded += (_, _) =>
        {
            Root.XamlRoot.Changed += (_, _) => SizeVideoToMonitor(); // a scale change (and every resize: then a no-op)
            SizeVideoToMonitor();
        };
        _player.PlaybackSession.NaturalVideoSizeChanged += (_, _) => _ui.TryEnqueue(PlaceVideo);
        // Changed can be raised under the source's starvation lock (on a Media Foundation thread): the file write is queued
        // to the UI thread, with the time it happened.
        _status.Changed += () => LogLater($"buffering line: {(_status.ShowBuffering ? "shown" : "hidden")}");
        if (_media is not null)
        {
            _screen.Changed += QueueMediaRefresh;
            _view.TimelineTick += UpdateMediaTimeline;
        }
        _screen.Changed += QueueAwakeRefresh;
        _view.TimelineTick += RefreshAwake; // a safety net: a missed minimise or restore heals within a tick (transitions only)
        _view.Tick += ChapterHintTick; // M9: the chapter hint clears once playback has passed the chapter's start
        _saverGuard = new ScreenSaverGuard(_hwnd, _awake.ShouldBlockScreenSaver);
        Closed += OnClosed;
        AppWindow.Changed += OnAppWindowChanged;
        ToggleFullscreen();

        // M10: the verdict, the sweep and the hand-off file, on a worker; set before the ready screen's check, which waits for it.
        StartUpdateStartup(launch, error);
        if (error is not null) ShowError(error);
        else if (launch?.Source is null) ShowReady();
        else _ = StartAsync();
        FirstRunAtLaunch(launch);
        // The launch's item is published at once (Playing: the app's own start is a Play), not on the first screen change,
        // which a normal start may never make (the card stays None through the opening and Playing).
        if (_launch?.Source is not null) RefreshMediaControls();
        RefreshAwake();
#if DEBUG
        DevStatsAtLaunch(launch);
        DevPicturesAtLaunch(launch);
        DevScriptAtLaunch(launch);
#endif
    }

    /// <summary>A scrub on the bar's line (a click, or a drag's release), UI thread: ignored before an item has opened.</summary>
    void ScrubTo(TimeSpan target, string why)
    {
        if (!PlaybackReady) return;
        UserSeek(); // ends the Home window and any late jump
        SeekTo(target, why);
    }

    /// <summary>
    /// The bar's times: a pending seek's target (queued, else in flight; else a Retry's start until its item has opened) or
    /// the position, and the duration.
    /// </summary>
    (TimeSpan Position, TimeSpan Duration)? ShownTimes()
    {
        if (_closed || _pipeline is null) return null;
        try
        {
            var session = _player.PlaybackSession;
            return (_skips.Queued ?? _skips.InFlight ?? _pendingStart?.Start ?? session.Position, session.NaturalDuration);
        }
        catch (Exception ex)
        {
            AppLog.Warn($"bar: reading the position failed: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// The resume tracker's playback (any thread: its saves run on the timer thread): the bar's times, which read only the
    /// skip coalescer (locked), the pending start (volatile) and the agile playback session. Once the window has closed, the
    /// times read just before it did (the close save runs after <c>_closed</c> is set).
    /// </summary>
    (TimeSpan Position, TimeSpan Duration)? ResumeTimes() =>
        _closed ? _closeTimes is { } t ? (t.Item1, t.Item2) : null : ShownTimes();

    /// <summary>The paused card's chips for the current selection.</summary>
    IReadOnlyList<Chip> PausedChips() =>
        _pipeline is { } p && _env is { } env
            ? CardModel.Chips(p.Source.Video, env.DolbyVisionInstalled, p.Selection.Audio, p.Selection.Subtitle)
            : [];

    /// <summary>
    /// A later launch, redirected to this Marquee (UI thread); <paramref name="args"/> is null when it gave no source. The
    /// window comes to the front (a minimized one is restored first). Without a source that is all: nothing is replaced.
    /// With one, it replaces what is there (<see cref="Replace"/>).
    /// </summary>
    internal void OnRedirected(LaunchArgs? args)
    {
        AppLog.Info($"activation: redirected (source given: {(args?.Source is null ? "no" : "yes")})");
        if (_closed)
        {
            // Posted just before the close began, run after its teardown: a new Marquee opens it (design M6 "Hardening").
            SingleInstance.KeepWhileClosing(args);
            return;
        }
        // Win32, so a minimized window comes back whatever its presenter (it starts full screen).
        if (IsIconic(_hwnd)) ShowWindow(_hwnd, SW_RESTORE);
        Activate();
        // The redirecting launch allowed this process to take the foreground (AllowSetForegroundWindow).
        if (!SetForegroundWindow(_hwnd)) AppLog.Warn("activation: the window could not be brought to the front");
        if (args?.Source is not null) Replace(args);
    }

    /// <summary>
    /// A source handed over by a later launch (UI thread; design M5 "Single instance"). Latest wins: its ticket makes every
    /// open still under way stale. Then, before any await:
    /// <list type="bullet">
    /// <item>The ready screen (idle) goes for good: the source takes the first-open path, auto-HDR included. The first-run
    /// card, if open, stays; closing it later never brings the ready screen back.</item>
    /// <item>An item (playing, paused, finished, the error card, or still opening): its resume point is saved first, while
    /// the bar's times still read it; then it is torn down as Retry does (unsubscribed, off the player, disposed on a worker)
    /// and everything per item starts afresh: the status, the screen's opening rule and any error, the skips, the track
    /// choice, the Retry point (a new epoch), the title, the resume tracker. The panel closes; the first-run card stays.</item>
    /// </list>
    /// The new item then opens under the same player as a first open does: the launch's auto-HDR rule (an HDR item after
    /// SDR switches and waits for the display; SDR after an item this session switched restores now), its resume, its title.
    /// <para>
    /// M6: a file dropped or picked in the window comes here too (<see cref="OpenLocal"/>), with
    /// <paramref name="resolvePlaylist"/>: after the teardown, a playlist is read off the UI thread and replaced by its first
    /// playable entry; one that can't be read, or has nothing to play, shows the error card with Close only.
    /// </para>
    /// </summary>
    async void Replace(LaunchArgs args, bool resolvePlaylist = false)
    {
        int ticket = _tickets.Begin();
        try
        {
            if (_ready is { } ready)
            {
                ready.Hide();
                _ready = null; // CloseFirstRun shows it again only while it exists
                _screen.SetReady(false);
                RefreshOled();
                AppLog.Info($"ready screen: a {SourceKind(args.Source!)} was handed over; it opens as a first launch (the ready screen is gone)");
            }
            else AppLog.Info($"replace: the {DescribeItem()} item is replaced by a {SourceKind(args.Source!)}");
            CloseUpdateCard("new item"); // M10: the user went back to watching (the ready screen, if any, is gone already)

            // 1. The resume point of what is there, while the bar's times still read it. Then that tracker stops (its timer
            // can't save the new item's position under the old key: it reads nothing once it isn't the window's).
            if (_resume is { } tracker)
            {
                AppLog.Info(tracker.TrySaveNow() is { } saved ? $"resume: saved at {Clock(saved)} (replace)" : "resume: nothing to save (replace)");
                tracker.Dispose();
            }
            FlushAudioSync("replace"); // a change still settling is saved; the new item opens with the window's value
            _pipeline?.StopRetimes(); // no re-time run ends after the flush (it would save nothing anyway: fix round 1)
            FlushSubtitleSync("replace", _resume); // under the old item's key; then the new item's offsets start empty
            ResetSubtitleSync();

            // 2. The old pipeline stops being current (its callbacks, and Media Foundation's failures for its item, are
            // ignored from here on), as in Retry.
            var old = _pipeline;
            _pipeline = null;
            _onPlayer = null;
            _pendingStart = null;
            ClosePanel("replace");
            if (_menu.IsOpen)
            {
                _menu.Hide(); // its Play/Pause and tracks were the old item's
                AppLog.Info("menu: closed, replace");
            }
            _menuPipeline = null;
            _ = _audioCycle.TakePending(null); // a queued A press belonged to the old item
            old?.Unsubscribe();
            if (old is not null)
            {
                try { _player.Source = null; }
                catch (Exception ex) { AppLog.Warn($"replace: clearing the player's source failed: {ex.Message}"); }
            }

            // 3. A clean slate for the new item.
            _skips.Release("replace");
            _status.Reset();
            _statusOverlay.Reset();
            _screen.Retrying(false);
            _screen.ClearError();
            _screen.Reopening();
            _screen.OpenStarted(); // the opening line's second counts from here (the teardown and a playlist's read count too)
            _noRetry = false;
            _playedOnce = false;
            _subtitleOverlay.Show(null);
            HidePicture();
            _carry = null;
            ResetChapters(); // no hint, and no ticks until the new item has opened
            _ = _retryPoint.Take(); // a new epoch: a capture the old pipeline still makes is ignored
            _retryPoint.StartLanded(); // the new item starts from its own start, not the old failure's
            _title = null;
            _match = null;
            _next = null;
            _nextScan = null; // a scan still running for the old item drops its answer
            _localName = null;
            _itemStarted = false;
            // The old item's HDR kind is no longer known: a window move before the new item's PrepareDisplayAsync leaves
            // the display alone. (_hdrTarget stays: PrepareDisplayAsync sets both again.)
            _contentIsHdr = null;
            RecordHdrUserOn(null); // unknown until the new item's PrepareDisplayAsync: reads as "—"
            // Stats: the new item's figures from scratch (the rings, the speed baseline, the seeks). The panel stays open
            // and shows the new item once _launch is set below (its rows read "—" until it opens).
            Interlocked.Exchange(ref _seeksLanded, 0);
            _statsModel.Reset();
            lock (_resumeGate)
            {
                _resumeLandPending = false;
                _isPlaying = false;
            }
            var opened = _firstOpened;
            _firstOpened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Interlocked.Exchange(ref _openedOnce, 0);
            _resume = NoResume(args) ? null : NewTracker();
            opened.TrySetResult(); // a late-identity worker still waiting for the old item wakes and finds it replaced
            _launch = args;
            Title = "Marquee";
            _view.Refresh();
            if (_stats.IsShown) RenderStats();
            RefreshMediaControls(); // the old item's title and Next go
            RefreshAwake();

            // 4. The old pipeline is disposed on a worker (disposing waits briefly for the pump thread).
            if (old is not null)
            {
                await Task.Run(old.Dispose);
                AppLog.Info("replace: the old pipeline is disposed");
            }
            if (_closed || Superseded(ticket)) return;

            // 5. A dropped or picked playlist: its first playable entry, read on a worker (a share can be slow to answer).
            if (resolvePlaylist)
            {
                if (await ResolvePlaylistAsync(args.Source!, ticket) is not { } resolved) return;
                args = resolved;
            }

            // 6. The new item, as a first open.
            _opening = true;
            try { await OpenAsync(args, ticket, TimeSpan.Zero, carry: null); }
            finally
            {
                if (_tickets.IsLatest(ticket)) _opening = false;
            }
        }
        catch (Exception ex)
        {
            AppLog.Error($"replace failed: {ex}");
            if (_tickets.IsLatest(ticket)) _opening = false; // or Retry stays blocked for good
            if (!_closed && _tickets.IsLatest(ticket)) ShowError(ErrorMessages.Unexpected);
        }
    }

    /// <summary>
    /// <see cref="Replace"/>'s step for a dropped or picked file (UI thread, after the old item's teardown): a playlist is read
    /// on a worker and replaced by its first playable entry; anything else comes back as it is. The result is the item's launch
    /// (<c>_launch</c>), or null when this open stops: superseded, closed, or the playlist can't be read or has nothing to play,
    /// which shows the error card with Close only (a Retry would read the same file again).
    /// </summary>
    async Task<LaunchArgs?> ResolvePlaylistAsync(string path, int ticket)
    {
        string? error = null;
        LaunchArgs? parsed = null;
        try
        {
            parsed = await Task.Run(() => LaunchArgs.Parse(["--", path]));
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException
                                       or ArgumentException or NotSupportedException)
        {
            AppLog.Error($"open: the playlist could not be played: {ex.GetType().Name}: {ex.Message}");
            // "… has nothing to play." is written for the user; a playlist that can't be read gets the file's line.
            error = ex is InvalidDataException ? ex.Message : ErrorMessages.CantOpenFile;
        }
        if (_closed || Superseded(ticket)) return null;
        if (parsed?.Source is { } source)
        {
            var launch = new LaunchArgs(source, Log: false, OverlayCheck: false, FromPlaylist: parsed.FromPlaylist);
            _launch = launch;
            return launch;
        }
        // Nothing opens: no tracker for this item (it would have nothing to save), and no Retry.
        _resume?.Dispose();
        _resume = null;
        _noRetry = true;
        ShowError(error ?? ErrorMessages.CantOpenFile);
        return null;
    }

    /// <summary>
    /// No resume for this launch (no tracker: nothing read, nothing saved): a check mode, or, in a Debug build, a dev script
    /// run, which must not touch the owner's resume data.
    /// </summary>
    static bool NoResume(LaunchArgs launch) => launch.IsCheckMode
#if DEBUG
        || DevScriptSet
#endif
        ;

    /// <summary>A new tracker for the current item: its playback reads the bar's times only while it is the window's.</summary>
    ResumeTracker NewTracker()
    {
        ResumeTracker? tracker = null;
        tracker = new ResumeTracker(_services.Resume, TimeProvider.System,
            () => ReferenceEquals(_resume, tracker) ? ResumeTimes() : null, AppLog.Info);
        return tracker;
    }

    /// <summary>
    /// After an await: false while <paramref name="ticket"/> is the latest open's; otherwise a newer launch (or Retry) took
    /// over, which is logged, and the caller stops.
    /// </summary>
    bool Superseded(int ticket)
    {
        if (_tickets.IsLatest(ticket)) return false;
        AppLog.Info("open: superseded by a newer launch");
        return true;
    }

    /// <summary>What the replaced item was doing, for the log.</summary>
    string DescribeItem() => _screen.State switch
    {
        { Card: Card.Error } => "error card",
        { Card: Card.Finished } => "finished",
        { Card: Card.Paused } => "paused",
        _ => _pipeline is null ? "opening" : "playing",
    };

    /// <summary>A stream or a file, for the log (never the address or the path).</summary>
    static string SourceKind(string source) =>
        source.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || source.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            ? "stream" : "file";

    // ---- The ready screen and the first-run card (design M5 "Launched with no source", "First-run card") ----

    /// <summary>
    /// Marquee's own page in Settings → Default apps: its RegisteredApplications name, or a Store copy's AUMID (the plain page
    /// when that is unknown).
    /// </summary>
    string DefaultAppsUri => DefaultAppsLink.For(_services.Packaged, _services.Aumid);

    /// <summary>A launch without a source: the ready screen. Closing the window exits, as always.</summary>
    void ShowReady()
    {
        _ready = new ReadyScreen(OverlayLayer);
        _ready.SetupClicked += () => ShowFirstRun("the Setup link");
        _ready.OpenClicked += () => OpenPicker("the Open file link");
        _ready.UpdateClicked += () => OpenUpdateCard("ready screen"); // M10: the offer line's link
        _view.ReadyBottom = () => _ready?.Bottom; // a drop's notice goes below the block
        _ready.SizeChanged += _view.PlaceNotice; // and follows it when its line wraps beside the stats panel
        _ready.KeepLeftOf(StatsTextRight()); // the panel may already show
        _ready.Show();
        _screen.SetReady(true);
        RefreshOled();
        AppLog.Info("ready screen shown");
        StartUpdateCheck("ready screen"); // M10: a calm moment
    }

    /// <summary>
    /// The first-run card at launch: while Marquee isn't the .m3u default and the card wasn't dismissed for this version;
    /// never in a check mode, nor when the command line couldn't be read (then it can't tell a check mode). M6: never on a
    /// launch that opens a local file (Explorer, Open with): its step is for Stremio's hand-off, and nothing asks for the video
    /// default (design "Registration for video files"). A playlist launch shows it as before, whatever its entry: Stremio's
    /// hand-off is a playlist.
    /// </summary>
    void FirstRunAtLaunch(LaunchArgs? launch)
    {
        if (launch is { IsCheckMode: false, FromPlaylist: false, Source: { } source } && LocalSource.IsLocal(source))
        {
            AppLog.Info("first-run card: hidden (local file)");
            return;
        }
        _isM3uDefault = IsM3uDefault();
        bool show = launch is { IsCheckMode: false }
            && FirstRun.ShouldShow(_services.FirstRun.Load(), _isM3uDefault, _services.Version);
        var why = launch is null ? ", launch args error" : launch.IsCheckMode ? ", check mode" : "";
        AppLog.Info($"first-run card: {(show ? "shown" : "hidden")} (default={(_isM3uDefault ? "yes" : "no")}{why})");
        if (show) ShowFirstRun(null);
    }

    /// <param name="why">What opened it (the Setup link), or null at launch (already logged).</param>
    void ShowFirstRun(string? why)
    {
        if (_closed || _firstRunOpen) return;
        // M10 (pre-flight U6): the two cards share the corner and never show together.
        if (_updateCardOpen)
        {
            AppLog.Info($"first-run card: not shown ({why ?? "launch"}), the update card is open");
            return;
        }
        if (why is not null)
        {
            _isM3uDefault = IsM3uDefault();
            AppLog.Info($"first-run card: shown ({why}, default={(_isM3uDefault ? "yes" : "no")})");
        }
        // The toggle shows the consent in effect (read from the first-run state at startup, then set by the toggle). M10: the
        // update check's switch shows the setting as saved (unreadable settings read off), and only where a check exists.
        _firstRun.Prepare(_isM3uDefault, _hdr.AutoSwitch, UpdateSwitchState());
        _firstRunOpen = true;
        _ready?.Hide(); // the card takes the ready screen's place at the top-left
        _screen.SetSetupCardOpen(true); // the view shows it (unless the error card is up)
        DiscloseOnFirstRun(); // M10: the switch row is the disclosure
    }

    /// <summary>Done (dismissed for this version, saved) or Not now (this run only): back to the ready screen or playback.</summary>
    void CloseFirstRun(bool dismiss)
    {
        if (_closed || !_firstRunOpen) return;
        _firstRunOpen = false;
        _screen.SetSetupCardOpen(false);
        _ready?.Show();
        RefreshOfferLines(); // M10: the ready screen's offer line, now that it shows again
        if (!dismiss) AppLog.Info("first-run card: Not now");
        else if (_services.FirstRun.Dismiss(_services.Version)) AppLog.Info($"first-run card: Done (dismissed for {_services.Version})");
        else AppLog.Warn($"first-run card: Done, but the dismissal for {_services.Version} was not saved (it shows again next launch)");
    }

    /// <summary>
    /// The consent toggle: saved the moment it changes and handed to the HDR session. It applies from the next open (the
    /// display as it is stays): turning it off never restores a display this session already switched.
    /// </summary>
    void OnAutoHdrChanged(bool on)
    {
        if (_closed) return;
        _hdr.AutoSwitch = on;
        if (_services.FirstRun.SetAutoHdr(on))
            AppLog.Info($"first-run card: auto-HDR {(on ? "on" : "off")} (saved; applies from the next open)");
        else
            AppLog.Warn($"first-run card: auto-HDR {(on ? "on" : "off")} for this run only; it was not saved");
    }

    async void OpenDefaultApps()
    {
        AppLog.Info("first-run card: Open Default apps");
        try
        {
            if (!await Windows.System.Launcher.LaunchUriAsync(new Uri(DefaultAppsUri)))
                AppLog.Warn("first-run card: Settings did not open");
        }
        catch (Exception ex)
        {
            AppLog.Warn($"first-run card: Settings did not open: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>Back from Settings (the window regains focus): re-check the .m3u default and update step 2's ✓.</summary>
    void OnWindowActivated(object sender, WindowActivatedEventArgs e)
    {
        if (_closed || e.WindowActivationState == WindowActivationState.Deactivated || !_firstRunOpen) return;
        var isDefault = IsM3uDefault();
        if (isDefault == _isM3uDefault) return;
        _isM3uDefault = isDefault;
        _firstRun.SetDefault(isDefault);
        AppLog.Info($"first-run card: default={(isDefault ? "yes" : "no")} (re-checked on activation)");
    }

    /// <summary>Reads the .m3u UserChoiceLatest, then UserChoice (read only); a failure reads as "not the default", never a crash.</summary>
    bool IsM3uDefault()
    {
        try
        {
            return _services.Registration.IsM3uDefault(_services.Aumid);
        }
        catch (Exception ex)
        {
            AppLog.Warn($"first-run card: the .m3u default could not be read: {ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    // ---- Opening a file in the window (design M6 "Opening a file"): a drop, the ready screen's Open file, Ctrl+O. Each goes
    // through the one replace path a redirected launch takes (latest wins by its ticket). ----

    /// <summary>The extensions a drop accepts: the video types and the playlists Marquee registers for.</summary>
    static readonly HashSet<string> OpenableTypes =
        new(RegistrationEntries.VideoTypes.Concat(RegistrationEntries.FileTypes), StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The one entry for a file dropped or picked in the window (UI thread): it replaces what is there (<see cref="Replace"/>,
    /// which also takes the ready screen down), and a playlist plays its first playable entry. Ignored in a check mode, whose
    /// run is tied to the item it was started on.
    /// </summary>
    void OpenLocal(string path, string why)
    {
        if (_closed) return;
        if (_launch is { IsCheckMode: true })
        {
            AppLog.Info($"open: {why}, ignored in a check mode");
            return;
        }
        AppLog.Info($"open: {why}");
        Replace(new LaunchArgs(path, Log: false, OverlayCheck: false), resolvePlaylist: true);
    }

    /// <summary>Ctrl+O: Windows' file picker, at any time (playback keeps going while it is open).</summary>
    void OnOpenKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs e)
    {
        if (MenuOwnsKeys) return; // the open menu takes the key: not handled, so it reaches the menu
        e.Handled = true;
        OpenPicker("ctrl+o");
    }

    /// <summary>
    /// Windows' file picker (UI thread), owned by the window as an unpackaged app's must be: the video types and the playlists,
    /// plus every file. Playback keeps going while it is open; a pick replaces the item, Cancel changes nothing.
    /// </summary>
    async void OpenPicker(string why)
    {
        if (_closed) return;
        if (_pickerOpen)
        {
            AppLog.Info($"picker ({why}): already open");
            return;
        }
        _pickerOpen = true;
        try
        {
            var picker = new FileOpenPicker
            {
                SuggestedStartLocation = PickerLocationId.VideosLibrary,
                ViewMode = PickerViewMode.List,
            };
            foreach (var type in RegistrationEntries.VideoTypes.Concat(RegistrationEntries.FileTypes))
                picker.FileTypeFilter.Add(type);
            picker.FileTypeFilter.Add("*");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, _hwnd);
            AppLog.Info($"picker: open ({why})");
            var file = await picker.PickSingleFileAsync();
            if (_closed) return;
            if (file is null)
            {
                AppLog.Info("picker: cancelled");
                return;
            }
            if (string.IsNullOrEmpty(file.Path))
            {
                // A virtual item (a phone, a cloud placeholder without a path): nothing Marquee can read.
                AppLog.Info("picker: the picked item has no file path");
                _screen.ShowNotice(Notices.CantOpenThatFile);
                return;
            }
            OpenLocal(file.Path, $"picked ({why})");
        }
        catch (Exception ex)
        {
            AppLog.Warn($"picker ({why}) failed: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            _pickerOpen = false;
        }
    }

    /// <summary>
    /// A drag comes over the window: whether it holds a file Marquee opens is worked out once, here (the items are read
    /// asynchronously, under a deferral), and every <see cref="OnDragOver"/> answers from it. Only such a drag gets the copy
    /// cursor. One without (files of other types, folders) gets no cursor, so its drop never arrives: the notice line says
    /// "Marquee can't open that file" as it comes over instead, and nothing else changes. A drag of something other than
    /// files (text, a link) is left alone. No overlay is drawn over the picture.
    /// </summary>
    async void OnDragEnter(object sender, DragEventArgs e)
    {
        _oled.Input(InputKind.Mouse); // OLED care: a drag coming over the window is a move (it raises no pointer move)
        // The answer is replaced only once worked out (DragEnter can come again as the pointer crosses the window's own
        // elements; clearing it first would drop the copy cursor meanwhile). A stale "yes" can't open the wrong thing: the
        // drop reads the items again.
        var deferral = e.GetDeferral();
        try
        {
            bool files = e.DataView.Contains(StandardDataFormats.StorageItems);
            _dragAccepted = files && await FirstOpenableAsync(e.DataView) is not null;
            AnswerDrag(e);
            if (files && !_dragAccepted && !_closed)
            {
                AppLog.Info("drag: no file Marquee opens; notice shown");
                _screen.ShowNotice(Notices.CantOpenThatFile);
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn($"drag: reading the items failed: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            deferral.Complete();
        }
    }

    void OnDragOver(object sender, DragEventArgs e) => AnswerDrag(e);

    /// <summary>Copy for an acceptable drag, else none; the cursor's glyph only (no caption, no drop overlay).</summary>
    void AnswerDrag(DragEventArgs e)
    {
        bool accept = _dragAccepted && !_closed;
        e.AcceptedOperation = accept ? DataPackageOperation.Copy : DataPackageOperation.None;
        if (e.DragUIOverride is { } ui) ui.IsCaptionVisible = false;
    }

    /// <summary>
    /// A drop (only an acceptable drag gets here): the first file with a video or playlist extension, in the order given,
    /// opens; the rest are ignored. The items are read under the drop's deferral, which completes before the open starts.
    /// </summary>
    async void OnDrop(object sender, DragEventArgs e)
    {
        _dragAccepted = false;
        try
        {
            string? path;
            var deferral = e.GetDeferral();
            try
            {
                path = await FirstOpenableAsync(e.DataView);
                e.AcceptedOperation = path is null ? DataPackageOperation.None : DataPackageOperation.Copy;
            }
            finally
            {
                deferral.Complete();
            }
            if (_closed) return;
            if (path is null)
            {
                AppLog.Info("drop: no file Marquee opens; notice shown");
                _screen.ShowNotice(Notices.CantOpenThatFile);
                return;
            }
            OpenLocal(path, "dropped");
        }
        catch (Exception ex)
        {
            AppLog.Warn($"drop failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>
    /// The path of the first file in <paramref name="view"/>'s storage items whose extension Marquee opens, in the order
    /// given; null when there is none (folders and items without a file path are skipped).
    /// </summary>
    static async Task<string?> FirstOpenableAsync(DataPackageView view)
    {
        if (!view.Contains(StandardDataFormats.StorageItems)) return null;
        var items = await view.GetStorageItemsAsync();
        foreach (var item in items)
        {
            if (!item.IsOfType(StorageItemTypes.File) || string.IsNullOrEmpty(item.Path)) continue;
            if (OpenableTypes.Contains(Path.GetExtension(item.Path))) return item.Path;
        }
        return null;
    }

    const int SW_RESTORE = 9;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool SetForegroundWindow(IntPtr hWnd);

    const uint MONITOR_DEFAULTTONEAREST = 2;

    [DllImport("user32.dll")]
    static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    /// <summary>The title bar and taskbar icon, from the copy next to the exe (the exe's own icon is set at build time).</summary>
    void SetWindowIcon()
    {
        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "Marquee.ico");
        try { AppWindow.SetIcon(icon); }
        catch (Exception ex) { AppLog.Warn($"window icon not set: {ex.Message}"); }
    }

    // ---- Keys and clicks (design "Other keys and mouse"). Playback keys are no-ops before the media opens and after
    // teardown has started; F, Esc and double-click (full screen) work from the start, so a slow or failed open never traps
    // the user in full screen. ----

    bool PlaybackReady => !_closed && _pipeline is not null;

    /// <summary>Esc: closes the panel, else leaves full screen, else nothing.</summary>
    void OnEscape(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs e)
    {
        if (MenuOwnsKeys) return; // the open menu takes the key: not handled, so it reaches the menu
        e.Handled = true;
        if (_closed) return;
        if (_panel.IsOpen) ClosePanel("Esc");
        else if (AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen)
        {
            AppLog.Info("key: esc -> leave full screen");
            ToggleFullscreen();
        }
    }

    /// <summary>F: toggles full screen.</summary>
    void OnFullscreenKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs e)
    {
        if (MenuOwnsKeys) return; // the open menu takes the key: not handled, so it reaches the menu
        e.Handled = true;
        if (_closed) return;
        AppLog.Info("key: f -> toggle full screen");
        ToggleFullscreen();
    }

    /// <summary>
    /// Space: Retry while the error card shows (also when the open failed, so nothing is playing; nothing while a Retry is
    /// reconnecting); the Finished card's primary while it shows (<see cref="FinishedPlay"/>: Play next when offered, else
    /// Watch again); otherwise pause/play (<see cref="TogglePlay"/>). It works with the panel open and leaves the panel alone.
    /// </summary>
    void OnPlayPause(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs e)
    {
        if (MenuOwnsKeys) return; // the open menu takes the key: not handled, so it reaches the menu
        e.Handled = true;
        if (_closed) return;
        var state = _screen.State;
        if (state.Card == Card.Error)
        {
            if (!state.Retrying) Retry("space");
            return;
        }
        if (!PlaybackReady) return;
        if (_screen.State.Card == Card.Finished) FinishedPlay("space");
        else TogglePlay("space");
    }

    /// <summary>
    /// Pause while Playing, Buffering or Opening, or while a Play is still held (the player reports Paused until a start
    /// waiting on the network lands: <see cref="PlayIntent"/>); otherwise play (Paused, None, after the end). The model
    /// decides and records the choice first, so the screen follows the user's Play (the buffering line, no paused card)
    /// even while the player still reports Paused. It is the same <c>Play()</c> Windows' media controls end in, so a
    /// paused audio pick applies on it. A no-op before the media has opened.
    /// </summary>
    void TogglePlay(string why)
    {
        if (!PlaybackReady) return;
        try
        {
            var state = _player.PlaybackSession.PlaybackState;
            bool running = state is MediaPlaybackState.Playing or MediaPlaybackState.Buffering or MediaPlaybackState.Opening;
            // First: a pause during the opening shows the paused card too, and a Play counts before the player reports it.
            switch (_screen.TogglePlay(running))
            {
                case PlayToggle.Pause:
                    _status.OnPauseRequested();
                    AppLog.Info($"{why} -> pause{(running ? "" : $" (the player reports {state}: its start had not landed, the play was held)")}");
                    _player.Pause();
                    break;
                case PlayToggle.Play:
                    _status.OnPlayRequested();
                    AppLog.Info($"{why} -> play");
                    _player.Play();
                    CheckResync("play"); // an audio offset change held while paused goes now
                    break;
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn($"{why}: pause/play failed: {ex.Message}");
        }
    }

    /// <summary>
    /// The app's own Play (the first open, a Retry's or a resumed open's start, Watch again): recorded first, so while the
    /// player holds it behind a start waiting on the network, the screen shows the wait rather than a paused card or
    /// nothing, and a toggle pauses.
    /// </summary>
    void RequestPlay()
    {
        _screen.PlayRequested();
        _status.OnPlayRequested();
        _player.Play();
        CheckResync("play"); // an audio offset change held while paused goes now
    }

    /// <summary>A pause asked for outside the toggle (Windows' media keys): recorded first, as the toggle's Pause is.</summary>
    void RequestPause()
    {
        _screen.UserPaused();
        _status.OnPauseRequested();
        _player.Pause();
    }

    /// <summary>
    /// Windows' media keys and media flyout (<see cref="MediaControls"/>, UI thread). The controls report the play intent
    /// (Playing while a Play is held behind a start waiting on the network), so the play/pause key sends Pause there; Play
    /// and Pause are each idempotent and never re-issue a Play (Media Foundation applies the last Play or Pause when a held
    /// start lands). Nothing on the error card (its Retry is a button) or before the media has opened.
    /// <list type="bullet">
    /// <item>Pause: <see cref="RequestPause"/>, unless the paused card shows already (or the Finished card: nothing plays).</item>
    /// <item>Play on the Finished card: its primary (<see cref="FinishedPlay"/>: Play next when offered, else Watch again).</item>
    /// <item>Play while the paused card shows: <see cref="RequestPlay"/>. Otherwise it plays already (or a Play is held):
    /// nothing.</item>
    /// </list>
    /// </summary>
    void OnMediaKey(bool play)
    {
        if (_closed || !PlaybackReady) return;
        var card = _screen.State.Card;
        if (card == Card.Error) return;
        try
        {
            if (!play)
            {
                if (card is Card.Paused or Card.Finished)
                {
                    AppLog.Info($"media key pause: nothing to do (the {card} card shows)");
                    return;
                }
                AppLog.Info("media key -> pause");
                RequestPause();
            }
            else if (card == Card.Finished) FinishedPlay("media key");
            else if (card == Card.Paused)
            {
                AppLog.Info("media key -> play");
                RequestPlay();
            }
            else AppLog.Info("media key play: nothing to do (playing, or a Play is held)");
        }
        catch (Exception ex)
        {
            AppLog.Warn($"media key: pause/play failed: {ex.Message}");
        }
    }

    /// <summary>A screen change (any thread, often): one refresh of the media controls queued to the UI thread.</summary>
    void QueueMediaRefresh()
    {
        if (_closed || Interlocked.Exchange(ref _mediaRefreshQueued, 1) == 1) return;
        if (!_ui.TryEnqueue(RefreshMediaControls)) Interlocked.Exchange(ref _mediaRefreshQueued, 0);
    }

    /// <summary>A screen change (any thread, often): one display-awake evaluation queued to the UI thread.</summary>
    void QueueAwakeRefresh()
    {
        if (_closed || Interlocked.Exchange(ref _awakeRefreshQueued, 1) == 1) return;
        if (!_ui.TryEnqueue(RefreshAwake)) Interlocked.Exchange(ref _awakeRefreshQueued, 0);
    }

    /// <summary>The display request follows the play state and the window (UI thread): see <see cref="DisplayAwake"/>.</summary>
    void RefreshAwake()
    {
        Interlocked.Exchange(ref _awakeRefreshQueued, 0);
        if (_closed) return;
        var status = MediaControlsModel.From(hasItem: _launch?.Source is not null, _screen.State, nextAvailable: false).Status;
        _awake.Evaluate(status, IsIconic(_hwnd));
    }

    /// <summary>
    /// The media controls follow the screen (UI thread): the status and buttons from the intent-aware card
    /// (<see cref="MediaControlsModel.From"/>; Next while the Finished card offers Play next), the title (the cards'
    /// title, else "Marquee") and the timeline. <see cref="MediaControls"/> drops repeats.
    /// </summary>
    void RefreshMediaControls()
    {
        Interlocked.Exchange(ref _mediaRefreshQueued, 0);
        if (_closed || _media is null) return;
        var state = _screen.State;
        _media.Update(MediaControlsModel.From(hasItem: _launch?.Source is not null, state, nextAvailable: _next is not null));
        var display = MediaControlsModel.Display(_title);
        _media.SetTitle(display.Title, display.Subtitle);
        UpdateMediaTimeline(); // a pause freezes the position: the flyout gets where it stopped
    }

    /// <summary>The flyout's timeline from the bar's times (UI thread): on the bar's tick, after seeks and on screen changes.</summary>
    void UpdateMediaTimeline()
    {
        if (_closed || _media is null || ShownTimes() is not { } times) return;
        _media.SetTimeline(times.Position, times.Duration);
    }

    /// <summary>
    /// A click on the picture (the bar, its button, the cards and the panel take their own clicks): the model decides. A click
    /// while the panel is open only closes it; on the Finished and error cards it does nothing.
    /// </summary>
    void OnPlayerTapped(object sender, TappedRoutedEventArgs e)
    {
        if (_closed || _rightPress) return; // a right press is the menu's, never a click
        switch (_screen.Tap())
        {
            case TapResult.TogglePlay: TogglePlay("click"); break;
            case TapResult.ClosePanel: ClosePanel("a click outside it"); break;
        }
    }

    /// <summary>A double-click: full screen, and the play toggle its first click made is undone (so it doesn't pause).</summary>
    void OnPlayerDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (_closed || _rightPress) return;
        var result = _screen.DoubleTap();
        if (result.ToggleFullscreen)
        {
            AppLog.Info("double-click -> toggle full screen");
            ToggleFullscreen();
        }
        if (result.UndoPlayToggle) TogglePlay("double-click undoes the click");
    }

    /// <summary>M: mutes and unmutes, with a notice ("Muted", or the volume).</summary>
    void OnMuteKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs e)
    {
        if (MenuOwnsKeys) return; // the open menu takes the key: not handled, so it reaches the menu
        e.Handled = true;
        if (!PlaybackReady) return;
        try
        {
            var notice = _volume.ToggleMute();
            AppLog.Info($"key: m -> {notice}");
            _screen.ShowNotice(notice);
        }
        catch (Exception ex)
        {
            AppLog.Warn($"key: m failed: {ex.Message}");
        }
    }

    /// <summary>↑ / ↓: move in the panel while it is open, else volume ±5% on the curve (unmutes, with a notice).</summary>
    void OnUpKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs e) => UpDown(e, -1, +1);

    void OnDownKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs e) => UpDown(e, +1, -1);

    void UpDown(KeyboardAcceleratorInvokedEventArgs e, int panelMove, int volumeStep)
    {
        if (MenuOwnsKeys) return; // the open menu takes the key: not handled, so it reaches the menu
        e.Handled = true;
        if (_closed) return;
        if (_panel.IsOpen)
        {
            PanelKey(() => _panel.Move(panelMove));
            return;
        }
        if (!PlaybackReady) return;
        try
        {
            var notice = _volume.Step(volumeStep);
            AppLog.Info($"key: {(volumeStep > 0 ? "up" : "down")} -> {notice} (player volume {_player.Volume:0.000})");
            _screen.ShowNotice(notice);
        }
        catch (Exception ex)
        {
            AppLog.Warn($"key: volume failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Enter: picks in the open panel; else Retry while the error card shows (nothing while a Retry is reconnecting); else
    /// the Finished card's primary while it shows (<see cref="FinishedPlay"/>); else it is left alone.
    /// </summary>
    void OnEnterKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs e)
    {
        if (MenuOwnsKeys) return; // the open menu takes the key: not handled, so it reaches the menu
        if (_closed) return;
        var state = _screen.State;
        if (_panel.IsOpen)
        {
            e.Handled = true;
            PanelKey(_panel.PickFocused);
        }
        else if (state.Card == Card.Error)
        {
            e.Handled = true;
            if (!state.Retrying) Retry("enter");
        }
        else if (PlaybackReady && _screen.State.Card == Card.Finished)
        {
            e.Handled = true;
            FinishedPlay("enter");
        }
    }

    /// <summary>
    /// The Finished card's primary for a key (Enter, Space, the media key's Play): Play next while the card offers it (design
    /// M6 "Up next": Play next is the focused button), else Watch again as before. UI thread.
    /// </summary>
    void FinishedPlay(string why)
    {
        if (_next is not null) PlayNext(why);
        else WatchAgain(why);
    }

    /// <summary>
    /// Play next (the Finished card's button, or its keys): the next episode opens through the replace path, as a drop does;
    /// its resume applies normally (the finished item's entry was cleared by its real end). Only while the card shows it.
    /// </summary>
    void PlayNext(string why)
    {
        if (_closed || _screen.State.Card != Card.Finished || _next is not { } next) return;
        AppLog.Info($"play next ({why}): S{next.Season} · E{next.Episode}");
        OpenLocal(next.Path, "play next");
    }

    /// <summary>The Finished card's "Up next" line for the offered next episode (with its name once Cinemeta knows it), or null.</summary>
    string? UpNextLine() =>
        _next is { } next ? CardModel.UpNextLine(next.Season, next.Episode, _match?.EpisodeName(next.Season, next.Episode)) : null;

    /// <summary>
    /// The next episode of <paramref name="source"/> (a local file) in its folder, looked for on a worker
    /// (<see cref="NextEpisode.FindOnDisk"/>; its season and episode from the found file's name). The answer is kept only
    /// while this is still the item's latest scan (a replacement, or a Retry's new first open, supersedes it), and only while
    /// the Finished card isn't showing yet: one found after the end is not offered (the design). Never throws: a failure only
    /// means no Play next.
    /// </summary>
    async void FindNextEpisode(string source)
    {
        var scan = new object();
        _nextScan = scan;
        NextUp? found = null;
        try
        {
            found = await Task.Run(() =>
            {
                // A full path: a bare file name from the command line has no folder to list.
                var path = NextEpisode.FindOnDisk(Path.GetFullPath(source), msg => AppLog.Warn($"next episode: {msg}"));
                if (path is null) return null;
                var parsed = ReleaseName.Parse(Path.GetFileName(path));
                return parsed is { Season: int season, Episodes.Count: > 0 } ? new NextUp(path, season, parsed.Episodes[0]) : null;
            });
        }
        catch (Exception ex)
        {
            AppLog.Warn($"next episode: not looked for: {ex.GetType().Name}: {ex.Message}");
        }
        if (_closed || !ReferenceEquals(_nextScan, scan)) return;
        // The design: an answer not ready by the end isn't offered. A Finished card already showing keeps no Play next.
        if (found is not null && _screen.State.Card == Card.Finished)
        {
            AppLog.Info("next episode: found after the end; not offered");
            return;
        }
        _next = found;
        AppLog.Info(found is null ? "next episode: none in the folder" : $"next episode: S{found.Season} · E{found.Episode} in the folder");
        if (found is not null)
        {
            _view.Refresh();
            RefreshMediaControls(); // Next is enabled while the Finished card offers it
        }
    }

    /// <summary>Watch again (the Finished card): a seek to 0 on the same source, then Play. The card stays until Playing.</summary>
    void WatchAgain(string why)
    {
        if (!PlaybackReady) return;
        AppLog.Info($"watch again ({why})");
        UserSeek();
        SeekTo(TimeSpan.Zero, "watch again");
        try { RequestPlay(); }
        catch (Exception ex) { AppLog.Warn($"watch again: play failed: {ex.Message}"); }
    }

    /// <summary>
    /// Home: undoes a resume (back to 0) until the first other seek or 60 s after the resume, whichever comes first (owner
    /// ruling 6; the tracker keeps the window on its clock). Otherwise nothing.
    /// </summary>
    void OnHomeKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs e)
    {
        if (MenuOwnsKeys) return; // the open menu takes the key: not handled, so it reaches the menu
        e.Handled = true;
        if (!PlaybackReady || _resume is null) return;
        if (_resume.TryUndo())
        {
            AppLog.Info("key: home -> start over (the resume is undone)");
            _chapterHint.Clear(); // Home is no UserSeek (the Home window), so it clears the chapter hint itself
            SeekTo(TimeSpan.Zero, "home: start over");
        }
        else AppLog.Info("key: home -> nothing (no resume to undo)");
    }

    /// <summary>
    /// The one absolute-seek path (scrubs and Watch again; UI thread), through the skip coalescer (<see cref="SkipCoalescer.Scrub"/>):
    /// <list type="bullet">
    /// <item>Idle: the position is set now (the seek is in flight).</item>
    /// <item>A seek in flight (a skip, or an earlier scrub, maybe stalled behind the network): the target replaces any queued
    /// skip, and the source is asked to move the open seek there (<see cref="MarqueeSource.TryRetargetSeek"/>), so it lands
    /// once, on the newest target. Refused (its start was already taken, it is not open yet, Matroska's first seek is reading
    /// its index), the target stays queued and is set when the seek in flight lands.</item>
    /// <item>An audio switch: queued, and set once the switch is in effect.</item>
    /// </list>
    /// The target is clamped to [0, duration − 1 s] first (<see cref="SeekClamp.Target"/>, the source's own clamp), so the
    /// target the source reports at the landing is exactly the coalescer's (its "already landed" match). With an unknown
    /// duration the coalescer takes no scrub; Watch again then sets the position as before, untracked, when nothing is in
    /// flight or held.
    /// </summary>
    internal void SeekTo(TimeSpan target, string why)
    {
        if (_closed || _pipeline is not { Source: var source } || !source.Mss.CanSeek)
        {
            AppLog.Info($"{why}: seek to {Fmt(target)} ignored, the source can't seek");
            return;
        }
        var session = _player.PlaybackSession;
        try
        {
            var duration = session.NaturalDuration;
            if (duration <= TimeSpan.Zero)
            {
                if (_skips.InFlight is null && _skips.Queued is null && !_skips.AudioSwitchInFlight)
                {
                    session.Position = target;
                    AppLog.Info($"{why}: seek to {Fmt(target)} (unknown duration)");
                }
                else AppLog.Info($"{why}: seek to {Fmt(target)} ignored, unknown duration and a seek or an audio switch in flight");
                return;
            }
            target = SeekClamp.Target(target, duration);
            switch (_skips.Scrub(target, duration))
            {
                case ScrubAction.SetNow:
                    session.Position = target;
                    AppLog.Info($"{why}: seek to {Fmt(target)}");
                    break;
                case ScrubAction.TryRetarget:
                    // Only the seek the coalescer has in flight may move: the source refuses any other open seek.
                    if (_skips.InFlight is { } flying && source.TryRetargetSeek(target, expectedFrom: flying))
                    {
                        _skips.OnRetargeted(target);
                        AppLog.Info($"{why}: seek to {Fmt(target)}, the seek in flight was retargeted");
                    }
                    else
                        AppLog.Info($"{why}: seek to {Fmt(target)} queued: the seek in flight could not be retargeted, it follows the landing");
                    break;
                case ScrubAction.Queued:
                    AppLog.Info($"{why}: seek to {Fmt(target)} queued behind the audio switch");
                    break;
                default:
                    AppLog.Info($"{why}: seek to {Fmt(target)}: already the seek in flight");
                    break;
            }
            RefreshPanel(); // a scrub with the panel open: its audio rows are disabled while the seek is in flight
        }
        catch (Exception ex)
        {
            AppLog.Warn($"{why}: seek to {Fmt(target)} failed: {ex.Message}");
            _skips.Release("setting the position failed");
            _chapterHint.OnSeekFailed(target); // a chapter jump whose seek never started was never reached (UI thread)
            _ui.TryEnqueue(AfterSeekIdle); // idle again: a queued A press goes now
        }
    }

    void OnSkipBack(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs e) => Skip(-SkipCoalescer.BackStep, e);

    void OnSkipForward(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs e) => Skip(SkipCoalescer.ForwardStep, e);

    /// <summary>
    /// ← / →: back 5 s, forward 10 s (owner ruling 4), only when the source can seek. While a seek is in flight (it can sit behind a network stall)
    /// a press only moves the queued target (SkipCoalescer); the queued seek is set when the in-flight one lands.
    /// </summary>
    void Skip(TimeSpan delta, KeyboardAcceleratorInvokedEventArgs e)
    {
        if (MenuOwnsKeys) return; // the open menu takes the key: not handled, so it reaches the menu
        e.Handled = true;
        SkipPress(delta);
    }

    /// <summary>One ← / → press once the key is the player's (the Debug dev script presses here too).</summary>
    void SkipPress(TimeSpan delta)
    {
        if (_panel.IsOpen) return; // the panel swallows ← / →
        if (_closed || _pipeline is not { Source.Mss.CanSeek: true }) return;
        UserSeek(); // ends the Home window and any late jump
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
            _ui.TryEnqueue(AfterSeekIdle); // idle again: a queued A press goes now
        }
    }

    /// <summary>
    /// A seek landed (on the source's thread), a skip's, one of an audio switch's own seeks, or a Retry's start:
    /// <list type="bullet">
    /// <item>A Retry's start is no longer pending (<see cref="RetryPoint.StartLanded"/>).</item>
    /// <item>The current subtitle cues are cleared on the UI thread, so no stale line stays on screen; Media Foundation
    /// re-enters the cues active at the new start. The clear is queued here, synchronously: the source raises SeekLanded
    /// before it completes the seek's deferral, so the clear is queued before Media Foundation can resume and re-enter a cue.
    /// The same step arms the router's skip when the landing is past <paramref name="readTo"/> (the read position: a picture
    /// event read before it may have its clear in the unread gap, see <see cref="CueRouter"/>), with that same ordering.</item>
    /// <item>The queued skip or scrub, if any and not the <paramref name="target"/> that just landed, is set on the UI thread.
    /// During an audio switch the coalescer ignores the landing (it is the switch's), and a queued one waits for
    /// <see cref="OnAudioSwitched"/>. When nothing follows, a queued <c>A</c> press goes now, and an open panel's audio rows
    /// are enabled again (<see cref="AfterSeekIdle"/>).</item>
    /// </list>
    /// </summary>
    void OnSeekLanded(MediaPipeline pipeline, TimeSpan target, TimeSpan actual, TimeSpan? readTo)
    {
        Interlocked.Increment(ref _seeksLanded); // the stats panel's "seeks": every landed seek of the item
        _retryPoint.StartLanded(); // the player's position shows where playback is again (a Retry's start seek, say)
        ResumeLanded(); // a resumed open's start (or the scrub that moved it) is where playback is: saves may begin
        // The picture store's eviction measures from here (thread-safe), before the router forgets the cues on the UI thread.
        // Its playhead is in content time: the landing less the presented track's subtitle offset (M9), read from the
        // retimer, never the router, on this (the source's) thread (pre-flight F3).
        pipeline.Source.Pictures.SetPlayhead(actual - pipeline.PresentedOffset);
        _ui.TryEnqueue(() =>
        {
            if (!IsCurrent(pipeline)) return;
            var router = pipeline.Router;
            bool showing = router.Text is not null;
            router.ClearCurrent(actual, readTo); // with the skip of a landing past the read position, in this one step
            _chapterHint.OnLanded(target, actual); // only a chapter jump's own landing counts (its exact clamped target)
            bool past = readTo is { } read && actual > read;
            AppLog.Info($"subtitles: current cues cleared, the seek landed at {Fmt(actual)}" +
                $"{(showing ? " (a line was showing)" : "")}{(past ? $", past the read position {Fmt(readTo!.Value)}" : "")}");
            UpdateMediaTimeline(); // the flyout's position after a seek
        });
        // A queued target equal to the landed one (a retargeted seek that landed before OnRetargeted) is not set again.
        if (_skips.OnLanded(target) is { } next) SetQueuedSkip(next, $"the previous one landed at {Fmt(actual)}");
        else _ui.TryEnqueue(AfterSeekIdle); // idle again: a queued A press goes now, as one switch
    }

    /// <summary>
    /// No skip or scrub seek is in flight any more (it landed, or it was released: its start failed, setting the position
    /// failed). UI thread: a queued <c>A</c> press goes now, and an open panel's audio rows (disabled while the seek was in
    /// flight) are refreshed. Then an armed audio resync is checked: after the A press, whose switch would bind the offset
    /// itself (one jump, not two).
    /// </summary>
    void AfterSeekIdle()
    {
        if (_closed) return;
        ApplyPendingAudio();
        RefreshPanel();
        CheckResync("seek");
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
                AfterSeekIdle(); // on the UI thread already: a queued A press goes now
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
        _ui.TryEnqueue(() => { ApplyPendingAudio(); RefreshPanel(); CheckResync("switch"); });
    }

    /// <summary>
    /// The switch hold ended without the switch (a release, or its timeout; any thread, possibly the UI thread inside a
    /// read of <see cref="SkipCoalescer.AudioSwitchInFlight"/>): an open panel's audio rows are refreshed, queued so it never
    /// re-enters a refresh in progress.
    /// </summary>
    void OnAudioSwitchHoldEnded() => _ui.TryEnqueue(() => { ApplyPendingAudio(); RefreshPanel(); CheckResync("switch"); });

    // ---- Stats for nerds (design M7 "The panel"): I, the panel's [×], and the menu (Task 5) ----

    void OnStatsKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs e)
    {
        if (MenuOwnsKeys) return; // the open menu takes the key: not handled, so it reaches the menu
        e.Handled = true;
        ToggleStats("I");
    }

    /// <summary>
    /// Shows or hides the stats panel (UI thread). Shown: the rows are drawn at once (unknown ones read "—") and refreshed
    /// once a second; hidden: the timer stops. It stays open across items until closed, and never pauses or takes keys.
    /// </summary>
    internal void ToggleStats(string why)
    {
        if (_closed) return;
        if (_stats.IsShown)
        {
            _statsTimer.Stop();
            _stats.Show(false);
            _oled.SetStatsOpen(_stats.IsShown);
            AppLog.Info($"stats: hidden ({why})");
            return;
        }
        _statsModel.Reset(); // no speed averaged over the hidden time, no graph spliced across it
        _stats.Show(true);
        _oled.SetStatsOpen(_stats.IsShown);
        RenderStats();
        _statsTimer.Start();
        AppLog.Info($"stats: shown ({why})");
    }

    /// <summary>The space kept between the top-left text and the stats panel (the owner's ruling after the M7 check).</summary>
    const double StatsGap = 48;

    /// <summary>The x the top-left text keeps left of while the stats panel shows (its left edge less the gap), else null.</summary>
    double? StatsTextRight() => _stats.LeftEdge is { } edge ? edge - StatsGap : null;

    /// <summary>
    /// The stats panel showed, hid, or its left edge moved (UI thread): the cards, the ready screen and the top-left lines keep
    /// left of it, wrapping or trimming there, and are exactly as before once it hides.
    /// </summary>
    void KeepTextLeftOfStats()
    {
        var right = StatsTextRight();
        bool was = _statsTextHeld;
        _statsTextHeld = right is not null;
        _view.KeepTextLeftOf(right);
        _ready?.KeepLeftOf(right);
        var line = right is { } r
            ? $"stats: the top-left text keeps left of x={r:0} (the panel starts at {_stats.LeftEdge:0})"
            : "stats: the top-left text has the window's width again";
        // Once when the hold starts or ends; each move of the edge after that only with --log.
        if (was != _statsTextHeld) AppLog.Info(line);
        else AppLog.Detail(line);
    }

    /// <summary>
    /// The stats as masked text, for Copy debug info (UI thread): the rows, the version and a timestamp, through the log's
    /// masking. While the panel shows, its rows as drawn (no extra sample in its graphs); while hidden, one fresh tick of a
    /// model of its own, so the panel's rings are untouched (its Speed then reads "—": no second to average over). Null
    /// once closing, or if the snapshot fails: a copy never throws.
    /// </summary>
    internal string? DebugText()
    {
        if (_closed) return null;
        try
        {
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            // "X.Y.Z Store" for a Store copy (M11); the services keep the bare version, which the first-run dismissal compares.
            var version = BuildLabel.Version(_services.Version, _services.Packaged);
            if (_stats.IsShown && _statsModel.Rows.Count > 0) return _statsModel.DebugText(version, profile);
            var once = new StatsModel(TimeProvider.System);
            once.Tick(StatsNow());
            return once.DebugText(version, profile);
        }
        catch (Exception ex)
        {
            AppLog.Warn($"debug info: the snapshot failed: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Copy debug info (UI thread): <see cref="DebugText"/> on the clipboard, flushed so it stays after Marquee closes (a
    /// bug report is pasted later), then the notice. Nothing private is copied: the text went through the log's masking. A
    /// busy clipboard is logged, never thrown.
    /// </summary>
    void CopyDebugInfo(string why)
    {
        if (_closed || DebugText() is not { } text) return;
        try
        {
            var package = new DataPackage();
            package.SetText(text);
            Clipboard.SetContent(package);
            Clipboard.Flush();
        }
        catch (Exception ex)
        {
            AppLog.Warn($"debug info: not copied ({why}): 0x{ex.HResult:X8} {ex.Message}");
            return;
        }
        _screen.ShowNotice(Notices.DebugInfoCopied);
        AppLog.Info($"debug info: copied ({why}), {text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length} lines");
    }

    // ---- M7, the right-click menu (design "The menu"). It opens over the picture (and the paused card, which lets the
    // picture take the clicks around its text), never over the Error or Finished cards, the open track panel, the first-run
    // card or in a check mode. Opening it doesn't pause. ----

    /// <summary>
    /// Any press on the picture (also one a child handled): whether it is a right (or pen barrel) press. Mouse Tapped and
    /// DoubleTapped come from the left button only, so this guard should never act; it keeps a right-click from ever reaching
    /// the play toggle or the double-click's full screen should that change.
    /// </summary>
    void OnPlayerPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var props = e.GetCurrentPoint(VideoHost).Properties;
        _rightPress = props.IsRightButtonPressed || props.IsBarrelButtonPressed;
    }

    /// <summary>A right-click or press-and-hold on the picture: the menu at the pointer. Always handled: it is no click.</summary>
    void OnPlayerRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        e.Handled = true;
        ShowMenu("right-click", e.GetPosition(Root));
    }

    /// <summary>
    /// Shift+F10 or the Menu key (Root's accelerators): the menu at the window's centre-left. Pointer gestures are the
    /// picture's <see cref="OnPlayerRightTapped"/>; nothing listens to ContextRequested, so a right-click opens it once.
    /// </summary>
    void OnMenuKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs e)
    {
        if (MenuOwnsKeys) return;
        e.Handled = true;
        ShowMenu("keyboard", new Windows.Foundation.Point(72, Math.Max(0, Root.ActualHeight / 2 - 120)));
    }

    /// <summary>
    /// The menu is open: every Root accelerator returns at once without handling its key, so Space, Enter, the arrows and
    /// Esc reach the menu (WinUI offers a key to the window's accelerators before the focused item sees it).
    /// </summary>
    bool MenuOwnsKeys => _menu.IsOpen;

    /// <summary>
    /// The open menu goes when what is on screen no longer lets it open (the Error or Finished card, the panel, the
    /// first-run card). UI thread; queued by the screen's Changed.
    /// </summary>
    void CloseMenuIfCovered()
    {
        if (_closed || !(_menu.IsOpen || _menuOpen) || MenuMayOpen(out var why)) return;
        _menu.Hide();
        AppLog.Info($"menu: closed, {why}");
    }

    /// <summary>Whether the menu may open (or act) over what is on screen now; else why not.</summary>
    bool MenuMayOpen(out string why)
    {
        var card = _screen.State.Card;
        why = _panel.IsOpen ? "the panel is open" : _firstRunOpen ? "the first-run card is open" :
            _updateCardOpen ? "the update card is open" : _launch is { IsCheckMode: true } ? "check mode" : $"the {card} card shows";
        return ContextMenuModel.OpensOn(card, _panel.IsOpen) && !_firstRunOpen && !_updateCardOpen
            && _launch is not { IsCheckMode: true };
    }

    /// <summary>Opens the menu at <paramref name="at"/> (Root's coordinates), unless something on screen keeps its own clicks.</summary>
    void ShowMenu(string how, Windows.Foundation.Point at)
    {
        if (_closed || _menu.IsOpen) return;
        if (!MenuMayOpen(out var why))
        {
            AppLog.Info($"menu: not opened ({how}): {why}");
            return;
        }
        var card = _screen.State.Card;
        bool hasItem = PlaybackReady;
        _menuPipeline = _pipeline;
        var items = ContextMenuModel.Build(hasItem, playing: hasItem && card != Card.Paused, PanelRows() ?? [], _stats.IsShown,
            fullscreen: AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen, sync: MenuSyncNow(),
            chapters: hasItem ? MenuChaptersNow() : null, updateVersion: _offer?.Version.ToString(), oledCare: _oled.Enabled);
        try
        {
            _menu.Show(items, Root, at);
            // At once, not at the flyout's Opened: a screen change between ShowAt and Opened must still close it. The
            // flyout's Opened sets it again and its Closed clears it; a show that throws never sets it.
            _menuOpen = true;
        }
        catch (Exception ex)
        {
            AppLog.Warn($"menu: not opened ({how}): {ex.GetType().Name}: {ex.Message}");
            return;
        }
        AppLog.Info($"menu: opened ({how})");
    }

    /// <summary>
    /// A menu pick (UI thread). Audio and Subtitles go through the panel's own pick (<see cref="OnPanelPicked"/>) with the
    /// row as of now, so they act exactly as a pick in the panel: the current choice does nothing, the switch gate and a
    /// queued A press follow the panel's rules. A track pick for an item that is no longer current (a Retry or a new item
    /// since the menu opened) is dropped: track records match by value, and Off matches any item. Play/Pause and the track
    /// picks are dropped too if the screen no longer lets the menu open (a card came up as it was picked). The audio sync
    /// items (M9) take the J / K path (<see cref="AudioSyncPress"/>), and the subtitle sync items the G / H path
    /// (<see cref="SubtitleSyncPress"/>), under the same two guards; so do the chapter items (<see cref="JumpChapter"/>).
    /// </summary>
    void OnMenuInvoked(MenuAction action, object? choice)
    {
        if (_closed) return;
        if (action is MenuAction.PlayPause or MenuAction.Audio or MenuAction.Subtitle or MenuAction.AudioSync
                or MenuAction.SubtitleSync or MenuAction.Chapter or MenuAction.Update
            && !MenuMayOpen(out var why))
        {
            AppLog.Info($"menu: {action} ignored, {why}");
            return;
        }
        if (action is MenuAction.Audio or MenuAction.Subtitle or MenuAction.AudioSync or MenuAction.SubtitleSync
                or MenuAction.Chapter
            && (_menuPipeline is not { } built || !IsCurrent(built)))
        {
            AppLog.Info($"menu: {action} ignored, the item changed since the menu opened");
            return;
        }
        switch (action)
        {
            case MenuAction.PlayPause:
                AppLog.Info("menu: play/pause");
                TogglePlay("menu");
                break;
            case MenuAction.Audio or MenuAction.Subtitle:
                var section = action == MenuAction.Audio ? PanelModel.AudioSection : PanelModel.SubtitlesSection;
                if (PanelRows()?.FirstOrDefault(r => r.Section == section && Equals(r.Choice, choice)) is not { } row)
                {
                    AppLog.Info($"menu: {action} pick ignored, the track is gone");
                    return;
                }
                AppLog.Info($"menu: {action} -> {row.Label}");
                OnPanelPicked(row);
                break;
            case MenuAction.AudioSync when choice is SyncMove move:
                AppLog.Info($"menu: audio sync {move.ToString().ToLowerInvariant()}");
                AudioSyncPress(move, "menu");
                break;
            case MenuAction.SubtitleSync when choice is SyncMove move:
                AppLog.Info($"menu: subtitle sync {move.ToString().ToLowerInvariant()}");
                SubtitleSyncPress(move, "menu");
                break;
            case MenuAction.Chapter when choice is ChapterMove move:
                AppLog.Info($"menu: {(move == ChapterMove.Next ? "next" : "previous")} chapter");
                JumpChapter(move, null, "menu");
                break;
            case MenuAction.Chapter when choice is int index:
                AppLog.Info($"menu: chapter {index + 1}");
                JumpChapter(null, index, "menu");
                break;
            case MenuAction.OpenFile:
                AppLog.Info("menu: open file");
                OpenPicker("menu");
                break;
            case MenuAction.Fullscreen:
                AppLog.Info("menu: toggle full screen");
                ToggleFullscreen();
                break;
            case MenuAction.ToggleOledCare:
                AppLog.Info("menu: OLED care");
                ToggleOledCare("menu");
                break;
            case MenuAction.CopyDebugInfo:
                AppLog.Info("menu: copy debug info");
                CopyDebugInfo("menu");
                break;
            case MenuAction.ToggleStats:
                AppLog.Info("menu: stats for nerds");
                ToggleStats("menu");
                break;
            case MenuAction.Update:
                // M10: the user chose this moment. A playing item pauses through the play intent, as any card does (R14).
                AppLog.Info("update: offer shown on menu");
                if (PlaybackReady && _screen.State.Card == Card.None) RequestPause();
                OpenUpdateCard("menu");
                break;
        }
    }

    /// <summary>One tick (UI thread): the snapshot of now into the model, then the panel. A detailed log line has the rows.</summary>
    void RenderStats()
    {
        if (_closed || !_stats.IsShown) return;
        try
        {
            _statsModel.Tick(StatsNow());
            var rows = _statsModel.Rows;
            _stats.Render(rows, _statsModel.Speed, _statsModel.Buffer);
            if (AppLog.Detailed) AppLog.Detail("stats: " + string.Join(" | ", rows.Select(r => $"{r.Label}={r.Value}")));
            if (_statsFailing) AppLog.Info("stats: the tick works again");
            _statsFailing = false;
        }
        catch (Exception ex)
        {
            // Once until a tick succeeds again, not every second.
            if (!_statsFailing) AppLog.Warn($"stats: the tick failed: {ex.GetType().Name}: {ex.Message}");
            _statsFailing = true;
        }
    }

    /// <summary>
    /// What the stats panel shows, read now on the UI thread: only snapshots Marquee already keeps (the source's and the
    /// http source's thread-safe probes, the selection, the player's agile session), never a display query or a read.
    /// Windows HDR reads on while this session has it switched on, or when the user's own setting had it on at the prepare;
    /// unknown ("—") until a prepare has recorded it.
    /// </summary>
    StatsInput StatsNow()
    {
        var p = _pipeline;
        var source = p?.Source;
        var snapshot = source?.Snapshot();
        var http = p?.Http;
        var times = ShownTimes();
        var (viewWidth, viewHeight) = Viewport();
        var subtitle = p?.Selection.Subtitle;
        bool switched = _hdr.SwitchedOn; // a volatile read: never waits behind a switch in progress
        return new StatsInput(
            Location: _launch?.Source,
            Video: source?.Video,
            Audio: source?.Audio,
            AudioTrack: source?.SelectedAudio,
            AudioCompressed: source?.SelectedAudioCompressed ?? false,
            DolbyDecoderPresent: _env?.DolbyDecoderPresent ?? false,
            DvCodecString: source?.DvCodecString,
            DvLayersDropped: source?.DvLayersDropped ?? false,
            DolbyVisionInstalled: _env?.DolbyVisionInstalled ?? false,
            HdrOn: switched ? true : HdrUserOn,
            HdrSwitchedByMarquee: switched,
            ViewportWidth: viewWidth,
            ViewportHeight: viewHeight,
            VolumePercent: _volume.Percent,
            Muted: _player.IsMuted,
            Subtitle: subtitle,
            SubtitleCodec: p?.SubtitleCodec(subtitle),
            BytesDelivered: http?.BytesDelivered,
            Retries: http?.RetryCount,
            ReadAheadBuffered: snapshot?.ReadAheadBufferedBytes,
            ReadAheadCapacity: snapshot?.ReadAheadCapacityBytes,
            VideoAhead: snapshot?.VideoAhead,
            Position: times?.Position ?? TimeSpan.Zero,
            Duration: times is { Duration: var d } && d > TimeSpan.Zero ? d : null,
            Seeks: Volatile.Read(ref _seeksLanded),
            Sync: SyncStatsNow(p),
            Chapter: ChapterStatsNow(p));
    }

    /// <summary>
    /// The picture's size on screen in physical pixels (the Frames row): the natural size fitted into the monitor-sized
    /// player, scaled by the window's transform (1 in full screen; see <see cref="PlaceVideo"/>) and the display scale.
    /// (0, 0) before the media has a size.
    /// </summary>
    (int Width, int Height) Viewport()
    {
        double mw = Player.Width, mh = Player.Height;
        if (!(mw > 0 && mh > 0) || Root.XamlRoot is not { } xamlRoot || _pipeline is null) return (0, 0);
        double nw, nh;
        try
        {
            var session = _player.PlaybackSession;
            nw = session.NaturalVideoWidth;
            nh = session.NaturalVideoHeight;
        }
        catch (Exception)
        {
            return (0, 0);
        }
        if (!(nw > 0 && nh > 0)) return (0, 0);
        double fit = Math.Min(mw / nw, mh / nh) * VideoTransform.ScaleX * xamlRoot.RasterizationScale;
        return ((int)Math.Round(nw * fit), (int)Math.Round(nh * fit));
    }

#if DEBUG
    /// <summary>
    /// Debug builds only: <c>MARQUEE_DEV_STATS=1</c> in the environment (read once, here) shows the stats panel at startup, so
    /// an agent's unattended run can check it (the planner's ruling; no flag, so the launch contract is unchanged). Never in a
    /// check mode, whose overlays are its own.
    /// </summary>
    void DevStatsAtLaunch(LaunchArgs? launch)
    {
        if (launch is { IsCheckMode: true } || Environment.GetEnvironmentVariable("MARQUEE_DEV_STATS") != "1") return;
        ToggleStats("dev env");
        _devCopyPending = true;
    }

    /// <summary>
    /// Debug builds only, with <c>MARQUEE_DEV_STATS=1</c>: at the first MediaOpened, a fresh tick for the panel, then the
    /// menu's Copy debug info (the same path a pick takes), once, so an agent can read the clipboard.
    /// </summary>
    void DevCopyAtOpen()
    {
        if (_closed || !_devCopyPending) return;
        _devCopyPending = false;
        RenderStats();
        OnMenuInvoked(MenuAction.CopyDebugInfo, null);
    }

    /// <summary>
    /// Debug builds only: <c>MARQUEE_DEV_PICTURES=1</c> in the environment (read once, here) runs a short script on the first
    /// item for an agent's unattended picture-subtitle check (the planner's ruling; no flag). It is driven by the bar's 250 ms
    /// tick reading the shown position (a pending seek's target), never by timers of its own:
    /// the bar held up from 2.5 s to 4.5 s, one seek back to 0.5 s after the 5 s clear, then on that second pass one seek
    /// forward to 3.2 s at 1.5 s, and one S press at 3.5 s. The seeks take the bar's scrub path and the press the S key's.
    /// Each step logs <c>dev pictures: &lt;step&gt;</c>. Never in a check mode; it stops if the item changes.
    /// </summary>
    void DevPicturesAtLaunch(LaunchArgs? launch)
    {
        if (launch is { IsCheckMode: true } || Environment.GetEnvironmentVariable("MARQUEE_DEV_PICTURES") != "1") return;
        _devPictures = DevPicturesStep.HoldBar;
        _view.DevTick += DevPicturesTick;
    }

    void DevPicturesTick()
    {
        if (_closed || _devPictures == DevPicturesStep.Done) return;
        var pipeline = _pipeline;
        if (pipeline is null && _devPicturesPipeline is null) return; // the first item isn't open yet
        _devPicturesPipeline ??= pipeline;
        // Once it has its item, no pipeline (a replace's gap) is an item change too: a held bar is released at once.
        if (!ReferenceEquals(pipeline, _devPicturesPipeline))
        {
            if (_devPictures == DevPicturesStep.ReleaseBar) _screen.SetPointerOverBar(false);
            _devPictures = DevPicturesStep.Done;
            AppLog.Info("dev pictures: stopped, the item changed");
            return;
        }
        if (ShownTimes() is not { Position: var at }) return;
        double s = at.TotalSeconds;
        // A step advances even when its ScrubTo or S press is a no-op: the next one never waits for it.
        switch (_devPictures)
        {
            case DevPicturesStep.HoldBar when s >= 2.5:
                AppLog.Info("dev pictures: bar held");
                _screen.SetPointerOverBar(true);
                _devPictures = DevPicturesStep.ReleaseBar;
                break;
            case DevPicturesStep.ReleaseBar when s >= 4.5:
                AppLog.Info("dev pictures: bar released");
                _screen.SetPointerOverBar(false);
                _devPictures = DevPicturesStep.SeekBack;
                break;
            case DevPicturesStep.SeekBack when s >= 5.5:
                AppLog.Info("dev pictures: seek back to 0.5 s");
                _devPictures = DevPicturesStep.SeekForward;
                ScrubTo(TimeSpan.FromSeconds(0.5), "scrub");
                break;
            // The second pass: the position is the seek's target (0.5 s) at once, so a seek that never happened never matches.
            case DevPicturesStep.SeekForward when s is >= 1.5 and < 3.2:
                AppLog.Info("dev pictures: seek forward to 3.2 s");
                _devPictures = DevPicturesStep.PressS;
                ScrubTo(TimeSpan.FromSeconds(3.2), "scrub");
                break;
            case DevPicturesStep.PressS when s is >= 3.5 and < 5:
                AppLog.Info("dev pictures: S");
                _devPictures = DevPicturesStep.Done;
                NextSubtitleKey();
                break;
        }
    }

    enum DevPicturesStep { Off, HoldBar, ReleaseBar, SeekBack, SeekForward, PressS, Done }
#endif

    // ---- Track keys A, S, C (design "Track keys"). No-ops before the source opens, after teardown, and in the overlay check
    // (where real subtitles stay off, as for the panel's picks). ----

    bool TrackKeysLive => PlaybackReady && _launch is not { OverlayCheck: true };

    /// <summary>A: the next audio track in the panel's order. Applied through the panel's <see cref="PickAudio"/> when a
    /// switch can start now, else queued and applied when the switch in flight (or the start of playback) lets it.</summary>
    void OnAudioKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs e)
    {
        if (MenuOwnsKeys) return; // the open menu takes the key: not handled, so it reaches the menu
        e.Handled = true;
        if (!TrackKeysLive || _pipeline is not { } p) return;
        var tracks = p.Tracks.Audio;
        if (tracks.Count == 0) return;
        if (!p.Source.Mss.CanSeek && tracks.Count > 1)
        {
            AppLog.Info("key A: ignored, this source can't switch audio (no seeking)");
            return;
        }
        var press = _audioCycle.Press(tracks, p.Selection.Audio, CanSwitchAudioNow);
        if (press.Target is not { } target) return;
        _screen.ShowNotice(Notices.Audio(target, onlyTrack: tracks.Count == 1));
        AppLog.Info($"key A: audio -> {target.Label} ({(press.ApplyNow ? "now" : "queued")})");
        if (press.ApplyNow)
        {
            if (target.StreamIndex != p.Selection.Audio?.StreamIndex) PickAudio(p, target);
            _view.Refresh();
            RefreshPanel();
        }
    }

    /// <summary>A switches audio now only when nothing else is seeking: no audio switch and no ← / → seek in flight.</summary>
    bool CanSwitchAudioNow => AudioCycle.CanSwitchNow(CanSwitchAudio, _skips.InFlight is not null);

    /// <summary>Applies the track A queued while a switch could not start (UI thread), if a switch can start now.</summary>
    void ApplyPendingAudio()
    {
        if (!TrackKeysLive || !CanSwitchAudioNow || _audioCycle.Pending is null) return;
        if (_pipeline is not { } p) return;
        if (_audioCycle.TakePending(p.Selection.Audio) is not { } target) return;
        AppLog.Info($"key A: queued audio -> {target.Label} applied");
        PickAudio(p, target);
        _view.Refresh();
        RefreshPanel();
    }

    void OnSubtitleKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs e)
    {
        if (MenuOwnsKeys) return; // the open menu takes the key: not handled, so it reaches the menu
        e.Handled = true;
        NextSubtitleKey();
    }

    /// <summary>S: the next subtitle track, then Off, then wraps.</summary>
    void NextSubtitleKey() => SubtitleKey("S", (tracks, sel) => TrackCycle.NextSubtitle(tracks, sel.Subtitle));

    void OnCaptionsKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs e)
    {
        if (MenuOwnsKeys) return; // the open menu takes the key: not handled, so it reaches the menu
        e.Handled = true;
        SubtitleKey("C", (tracks, sel) => TrackCycle.ToggleCaptions(tracks, sel.Subtitle, sel.LastSubtitle));
    }

    void SubtitleKey(string key, Func<IReadOnlyList<SubtitleTrack>, TrackSelection, SubtitleTrack?> choose)
    {
        if (!TrackKeysLive || _pipeline is not { Selection: var selection, Router: var router } p) return;
        var tracks = p.Tracks.Subtitles;
        if (tracks.Count == 0)
        {
            _screen.ShowNotice(Notices.NoSubtitles);
            AppLog.Info($"key {key}: no text subtitle tracks");
            return;
        }
        var next = choose(tracks, selection);
        selection.PickSubtitle(next);
        router.Show(next?.StreamIndex);
        _screen.ShowNotice(Notices.Subtitles(next));
        AppLog.Info($"key {key}: subtitles -> {next?.Label ?? "off"}{(next is null ? "" : $" (stream {next.StreamIndex})")}");
        _view.Refresh();
        RefreshPanel();
    }

    // ---- The audio and subtitles panel (T, the bar's button, the paused card's language chip) ----

    void OnTogglePanel(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs e)
    {
        if (MenuOwnsKeys) return; // the open menu takes the key: not handled, so it reaches the menu
        e.Handled = true;
        TogglePanel("T");
    }

    void TogglePanel(string why)
    {
        if (_closed) return;
        if (_panel.IsOpen) ClosePanel(why);
        else OpenPanel(why);
    }

    /// <summary>↑, ↓ and Enter in the open panel.</summary>
    void PanelKey(Action action)
    {
        if (!_panel.IsOpen) return;
        RefreshPanel(); // the rows as of now: a switch hold that just timed out re-enables the audio rows
        action();
    }

    /// <summary>
    /// Audio picks are taken only once playback has started (MediaOpened, then the first Play), on a source that can seek,
    /// and not while a switch is in flight (Media Foundation's seeks for it have not all landed).
    /// </summary>
    bool CanSwitchAudio =>
        !_closed && _playedOnce && _pipeline is { Source.Mss.CanSeek: true } && !_skips.AudioSwitchInFlight;

    /// <summary>
    /// The panel's rows. Its audio rows are enabled only when a switch can start now (<see cref="CanSwitchAudioNow"/>): also
    /// not while a skip or scrub seek is in flight, so a panel pick never overlaps one. They are refreshed when it lands.
    /// </summary>
    IReadOnlyList<PanelRow>? PanelRows() =>
        _pipeline is { } p ? PanelModel.Rows(p.Tracks, p.Selection, CanSwitchAudioNow) : null;

    void OpenPanel(string why)
    {
        if (_closed || _panel.IsOpen) return;
        if (PanelRows() is not { } rows)
        {
            AppLog.Info($"panel: not opened ({why}), the source is not open yet");
            return;
        }
        _panel.Open(rows);
        _screen.SetPanelOpen(true);
        AppLog.Info($"panel: opened ({why}), audio switchable={CanSwitchAudioNow}: " +
            string.Join(" | ", rows.Select(r => $"{r.Section} {r.Label}{(r.Ticked ? " [ticked]" : "")}{(r.Enabled ? "" : " (disabled)")}")));
    }

    void ClosePanel(string why)
    {
        if (!_panel.IsOpen) return;
        _panel.Close();
        _screen.SetPanelOpen(false);
        AppLog.Info($"panel: closed ({why})");
    }

    void RefreshPanel()
    {
        if (_closed || !_panel.IsOpen || PanelRows() is not { } rows) return;
        _panel.Refresh(rows);
    }

    /// <summary>
    /// A pick (Enter or a click). Every pick closes the panel; picking the current choice does nothing else. An audio pick,
    /// the current track's too, is the newest intent: a queued <c>A</c> press is dropped, so it can't override the pick when
    /// the switch in flight lands.
    /// </summary>
    void OnPanelPicked(PanelRow row)
    {
        if (_closed || _pipeline is not { Selection: var selection, Router: var router } p) return;
        ClosePanel("a pick");
        if (row.Section == PanelModel.AudioSection && _audioCycle.Pending is { } dropped)
        {
            _audioCycle.Clear();
            AppLog.Info($"panel: the queued A press ({dropped.Label}) is dropped, the pick wins");
        }
        if (row.Ticked)
        {
            AppLog.Info($"panel: picked the current choice ({row.Section} {row.Label}), nothing to do");
            return;
        }
        if (row.Section == PanelModel.AudioSection && row.Choice is AudioTrack audio)
            PickAudio(p, audio);
        else if (row.Section == PanelModel.SubtitlesSection && row.Enabled)
        {
            var subtitle = row.Choice as SubtitleTrack; // null: Off
            selection.PickSubtitle(subtitle);
            router.Show(subtitle?.StreamIndex);
            AppLog.Info($"panel: subtitles -> {subtitle?.Label ?? "off"}" +
                $"{(subtitle is null ? "" : $" (stream {subtitle.StreamIndex})")}");
        }
        _view.Refresh(); // the paused card's chips follow the selection
    }

    /// <summary>
    /// An audio pick, recipe (b) of the M3 spike: only <c>AudioTracks.SelectedIndex</c> is set (no re-seek); Media Foundation
    /// runs the seeks and the source swaps the lane. While paused the switch waits for Play; the tick moves at once. Then the
    /// subtitle rule re-runs (unless the user picked a subtitle), and its answer is shown at once.
    /// </summary>
    void PickAudio(MediaPipeline pipeline, AudioTrack audio)
    {
        // The one gate for every audio pick (A, a queued A, the panel): never overlapping a switch or a skip seek in flight.
        if (!CanSwitchAudioNow)
        {
            AppLog.Info($"audio -> {audio.Label} ignored: a switch or a seek is in flight");
            return;
        }
        var (item, selection, router) = (pipeline.Item, pipeline.Selection, pipeline.Router);
        int index;
        try { index = pipeline.Source.AudioDescriptorIndex(audio.StreamIndex); }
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

    /// <summary>
    /// A seek's start request failed (no landing will come): ← / → start afresh instead of waiting out the timeout, and a
    /// queued <c>A</c> press goes now. The router's skip of an earlier landing past the read position is disarmed: this seek
    /// moved away from that landing, but has none of its own to judge.
    /// </summary>
    void OnSeekFailed(MediaPipeline pipeline, TimeSpan requested)
    {
        ResumeLanded(); // no landing will come: the tracker would otherwise never hear of Playing
        _skips.Release($"the start request for {Fmt(requested)} failed");
        _ui.TryEnqueue(() =>
        {
            if (IsCurrent(pipeline))
            {
                pipeline.Router.DisarmSkip();
                _chapterHint.OnSeekFailed(requested); // a chapter jump's own seek failed: the chapter was never reached
            }
            AfterSeekIdle();
        });
    }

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

    // ---- Full screen without a video surface rebuild (design "Other keys and mouse"). With Stretch=Uniform the
    // MediaPlayerElement sizes the video swap chain to itself: whenever its own size changes, WinUI calls
    // MediaPlayer.SetSurfaceSize and the picture freezes while Media Foundation rebuilds its output (100-175 ms measured on a
    // full-screen toggle). A render transform is not part of that size. So the player always has the monitor's size and, in a
    // window, is scaled down by its transform; a toggle then changes only the transform. ----

    /// <summary>
    /// The player takes the pixel size of the window's monitor, in DIPs at the window's scale: at the start, when the window
    /// moves to a monitor with another resolution or scale, and when the scale changes. Those are the only times its video
    /// surface is resized. A no-op otherwise. UI thread.
    /// </summary>
    void SizeVideoToMonitor()
    {
        if (_closed || Root.XamlRoot is not { } xamlRoot) return;
        double scale = xamlRoot.RasterizationScale;
        var monitor = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).OuterBounds;
        if (!(scale > 0 && monitor.Width > 0 && monitor.Height > 0)) return;
        double width = monitor.Width / scale, height = monitor.Height / scale;
        if (width == Player.Width && height == Player.Height) return;
        Player.Width = width;
        Player.Height = height;
        PlaceVideo();
    }

    /// <summary>
    /// Places the monitor-sized player in the window. Full screen: the identity. In a window: the picture inside the player
    /// (letterboxed there by Stretch=Uniform) is scaled uniformly and centred to fit the window, where Stretch=Uniform on a
    /// window-sized player would have put it; the player's own letterbox may reach past the window's edges. The overlays lay
    /// out against the window, never against the player. Then the picture subtitles are re-placed for the window as it is
    /// now (<see cref="PlacePicture"/>): this runs on a resize, full screen, another monitor or scale, and the video's natural
    /// size arriving or changing. UI thread.
    /// </summary>
    void PlaceVideo()
    {
        if (_closed) return;
        FitVideo();
        PlacePicture(forTheBar: false);
    }

    /// <summary>The player's transform for <see cref="PlaceVideo"/>; nothing while the window or the player has no size.</summary>
    void FitVideo()
    {
        double mw = Player.Width, mh = Player.Height, ww = VideoHost.ActualWidth, wh = VideoHost.ActualHeight;
        if (!(mw > 0 && mh > 0 && ww > 0 && wh > 0)) return;
        if (AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen)
        {
            SetVideoTransform(1, 0, 0);
            return;
        }
        double pw = mw, ph = mh; // the picture's rectangle in the player (the whole player until the media has a size)
        try
        {
            var session = _player.PlaybackSession;
            double nw = session.NaturalVideoWidth, nh = session.NaturalVideoHeight;
            if (nw > 0 && nh > 0)
            {
                double fit = Math.Min(mw / nw, mh / nh);
                pw = nw * fit;
                ph = nh * fit;
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn($"video placement: reading the video size failed: {ex.Message}");
        }
        double k = Math.Min(ww / pw, wh / ph);
        SetVideoTransform(k, (ww - mw * k) / 2, (wh - mh * k) / 2);
    }

    void SetVideoTransform(double scale, double x, double y)
    {
        VideoTransform.ScaleX = scale;
        VideoTransform.ScaleY = scale;
        VideoTransform.TranslateX = x;
        VideoTransform.TranslateY = y;
    }

    /// <summary>The first open. Retry waits for it (a source can fail while auto-HDR is still being prepared).</summary>
    async Task StartAsync()
    {
        var launch = _launch!;
        int ticket = _tickets.Begin();
        // The source, quoted so a path with spaces is masked whole (a query, ids, the profile folder, other folders). A file's
        // path is made full first: a relative or forward-slash path would otherwise escape the log's path masking.
        AppLog.Info($"opening \"{LoggedSource(launch.Source!)}\" (overlayCheck={launch.OverlayCheck} volumeCheck={launch.VolumeCheck})");
        _opening = true;
        _screen.OpenStarted(); // after a second without the item opening, the opening line shows
        try { await OpenAsync(launch, ticket, TimeSpan.Zero, carry: null); }
        finally
        {
            // A newer open (a replacement) owns the flag once it has taken over.
            if (_tickets.IsLatest(ticket)) _opening = false;
        }
    }

    /// <summary>A source for the log: a file's full path (the masking matches full paths), a stream's address as given.</summary>
    static string LoggedSource(string source)
    {
        if (!LocalSource.IsLocal(source)) return source;
        try { return Path.GetFullPath(source); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return Path.GetFileName(source); // not a path that opens: its last part is enough to tell
        }
    }

    /// <summary>
    /// Opens a pipeline on <paramref name="launch"/>'s media and plays it: an item's first open (the start, a replacement, a
    /// source handed to the ready screen), and every Retry. <paramref name="ticket"/> is the open's (latest wins): after each
    /// await, a stale open disposes what it made and stops (<see cref="Superseded"/>).
    /// <list type="bullet">
    /// <item>An item's first successful open prepares the display (auto-HDR), hooks the player (once per window), decides the
    /// resume, then plays. A Retry after a failed first open is that first open.</item>
    /// <item>Later (Retry) the player, the window and the HDR session are left as they are: no second auto-HDR, so Windows
    /// HDR is never toggled. The new item plays from <paramref name="start"/>, set once it has opened (see
    /// <see cref="PlayPending"/>), with the <paramref name="carry"/>'d track choice.</item>
    /// <item>A failure shows the error card (never a type name) and keeps the start for the next Retry.</item>
    /// </list>
    /// </summary>
    async Task OpenAsync(LaunchArgs launch, int ticket, TimeSpan start, TrackCarry? carry)
    {
        // The epoch of this open: its pipeline's failures, and its own, record where the next Retry starts.
        int epoch = _retryPoint.Epoch;
        // This item's tracker and first-opening signal: a replacement makes new ones, which this open never touches.
        var tracker = _resume;
        var firstOpened = _firstOpened;
        try
        {
            if (_env is not { } env)
            {
                env = await PlaybackEnvironment.DetectAsync(msg => AppLog.Warn($"environment: {msg}"));
                AppLog.Info($"environment: dolbyVisionInstalled={env.DolbyVisionInstalled} dolbyDecoderPresent={env.DolbyDecoderPresent}");
                _env = env;
                if (_closed || Superseded(ticket)) return;
            }

            // The title chain's local steps run alongside the first open, on their own worker; playback never waits for them.
            // Started once per item (a Retry reuses the task), never in a check mode.
            var localName = _localName ??= launch.IsCheckMode ? Task.FromResult<string?>(null) : StartLocalName(launch.Source!);
            bool firstOpen = !_itemStarted; // also a Retry after a failed first open: nothing has played yet
            // M6: a local file's next episode, looked for in its folder alongside the open (never awaited by it). Streams
            // never get Play next: Marquee can't know the next stream.
            if (firstOpen && !launch.IsCheckMode && LocalSource.IsLocal(launch.Source!)) FindNextEpisode(launch.Source!);

            // Opening reads the container synchronously (a network source can block for a long time): keep it off the UI thread.
            // The subtitle cue tracks are made, and the cues subscribed, on the same worker (see MediaPipeline.Open). There too,
            // on the first open, the resume store is read when the item's identity is already known.
            // The audio sync offset (M9): the stored one at the launch's first open, else the window's (Retry, replace).
            if (!await ReadAudioOffsetOnce(ticket)) return;
            var audioOffset = _audioWanted;
            ResumeDecision resume = default;
            var pipeline = await Task.Run(() =>
            {
                var opened = MediaPipeline.Open(launch.Source!, env, carry, audioOffset, _ui, IsCurrent,
                    state => OnOpenSourceState(state, ticket));
                if (firstOpen) resume = DecideResume(tracker, opened, localName);
                return opened;
            });
            if (_closed)
            {
                pipeline.Dispose();
                return;
            }
            if (Superseded(ticket))
            {
                _ = Task.Run(pipeline.Dispose); // never attached; disposing waits briefly for the pump thread
                return;
            }
            pipeline.RetryEpoch = epoch;
            Attach(pipeline, launch.OverlayCheck);
            IdentifyTitle(pipeline, launch, localName);
            // M9: the item's subtitle offsets on the new pipeline, here on the UI thread and before the player gets the item
            // (pre-flight F23): the entry's at a first open whose key was known, the window's book (carried) at a Retry.
            ApplySubtitleOffsetsAtOpen(pipeline, firstOpen ? resume.SubtitleOffsets : null);

            if (!firstOpen)
            {
                // Retry: the item opens paused; PlayPending sets the start and plays once it has opened.
                _pendingStart = new PendingStart(pipeline, start, Resume: false);
                _player.AutoPlay = false;
                _onPlayer = pipeline;
                _player.Source = pipeline.Item;
                AppLog.Info($"retry: new item set, it starts at {Fmt(start)} once opened");
                return;
            }

            // Auto-HDR, the launch's rule for every item: the display must be in HDR before the video opens, or Dolby Vision
            // never engages; SDR after an item this session switched HDR on for restores the user's setting now.
            await PrepareDisplayAsync(HdrContent.IsHdr(pipeline.Source.Video, env.DolbyVisionInstalled), ticket);
            if (_closed) return;
            // A newer launch replaced this item during the wait: it already took this (attached) pipeline down.
            if (Superseded(ticket)) return;

            if (!_playerHooked)
            {
                HookPlayer();
                _playerHooked = true;
                _player.AudioCategory = MediaPlayerAudioCategory.Movie;
            }
            _itemStarted = true;
            // No audio track is selected here: the ranked track is the first descriptor, so it plays without a switch.
            if (resume.Start is { } resumeAt)
            {
                // Resume: straight at the saved point, through the pending-start path a Retry uses (the item opens paused;
                // PlayPending seeks and plays at MediaOpened), so no 0:00 frame is played. The tracker hears of Playing only
                // once that seek has landed.
                lock (_resumeGate) _resumeLandPending = true;
                _pendingStart = new PendingStart(pipeline, resumeAt, Resume: true);
                _player.AutoPlay = false;
                _onPlayer = pipeline;
                _player.Source = pipeline.Item;
                return;
            }
            // The identity wasn't known yet: from 0, and the late identity may still jump once (within 30 s of opening).
            if (tracker is not null && !resume.Decided) WatchLateIdentity(tracker, firstOpened, pipeline, localName);
            _onPlayer = pipeline;
            _player.Source = pipeline.Item;
            // From 0, with no start seek: nothing to wait for. (A Retry after a failed first open is this open; its start must
            // not stay pending, or a later failure would record it instead of where playback was.)
            _retryPoint.StartLanded();
            RequestPlay();
            if (launch.OverlayCheck)
            {
                _overlayCheck = new OverlayCheck(this, Root, OverlayLayer, _player, DispatcherQueue, _subtitleOverlay, _oledView);
                _overlayCheck.Start();
            }
        }
        catch (Exception ex)
        {
            AppLog.Error($"open failed: {ex}"); // the exception (type, message, stack) stays in the log
            // A newer launch took over while this one was failing: its error card would cover the new item.
            if (Superseded(ticket)) return;
            _retryPoint.Capture(epoch, null, null, TimeSpan.Zero); // a Retry's start that never landed is kept
            // A file that can't be opened stays so on a Retry: its card has Close only (set before the card is drawn).
            if (ex is UnopenableFileException) _noRetry = true;
            ShowError(ErrorMessages.ForOpen(ex));
        }
    }

    /// <summary>
    /// An HTTP source's state, from its creation (inside <see cref="MediaPipeline.Open"/>, before any pipeline exists) on the
    /// source's threads. A retry is a stall: queued to the UI thread, and if <paramref name="ticket"/> is still the latest
    /// open's, the screen hears of it (the opening line reads "Waiting for the stream…"). The model ignores it once the item
    /// has opened, so a stall while it plays shows nothing here (the buffering rule decides that).
    /// </summary>
    void OnOpenSourceState(Marquee.Core.IO.SourceState state, int ticket)
    {
        if (state is not Marquee.Core.IO.SourceState.Retrying) return;
        _ui.TryEnqueue(() =>
        {
            if (!_closed && _tickets.IsLatest(ticket)) _screen.OpenStalled();
        });
    }

    /// <summary>
    /// The error card's Retry (its button, Enter or Space; UI thread). It rebuilds the media pipeline below the player: the
    /// old one is unsubscribed, taken off the player and disposed, the status and the error are cleared, and a new one is
    /// opened from where playback failed (or the seek in flight's target) with the same track choice. The player, the window
    /// and the HDR session stay. A Retry that fails shows the error card again; there's no cap.
    /// </summary>
    async void Retry(string why)
    {
        if (_closed || _screen.State.Card != Card.Error) return;
        if (_opening)
        {
            AppLog.Info($"retry ({why}): ignored, an open is under way");
            return;
        }
        if (_launch is not { Source: not null } launch)
        {
            AppLog.Info($"retry ({why}): nothing to retry, no media was given");
            return;
        }
        if (_noRetry)
        {
            AppLog.Info($"retry ({why}): ignored, the file can't be opened");
            return;
        }
        int ticket = _tickets.Begin();
        _opening = true;
        try
        {
            // The old pipeline stops being current first (its callbacks, and Media Foundation's failures for its item, are
            // ignored from here on); then the start is taken, which begins a new epoch: a capture the old pipeline still
            // manages to make carries the old epoch and is ignored.
            var old = _pipeline;
            _pipeline = null;
            _onPlayer = null;
            _pendingStart = null;
            // The card stays, with "Reconnecting…" and Retry disabled (Close stays live), until the new pipeline attaches or
            // fails: opening a network source can take until the give-up while the server is still down. Never the buffering
            // line (it is for real starvation). After the old pipeline stopped being current, so none of its errors ends it.
            _screen.Retrying(true);
            FlushAudioSync("retry"); // a change still settling is saved; the new item opens with the window's value
            old?.StopRetimes(); // no re-time run ends after the flush (it would save nothing anyway: fix round 1)
            FlushSubtitleSync("retry", _resume); // saved when the key is known; the book is carried either way
            var start = _retryPoint.Take() ?? TimeSpan.Zero;
            // The choice carries over; after a Retry whose open failed (no pipeline), the one carried into it. The subtitle
            // offsets wanted (M9, F7) are carried by the book (the new pipeline re-times them once it has attached); the carry
            // records them for this line, which names them whether or not there is a carry.
            if (old is not null) _carry = TrackCarry.From(old.Selection);
            var carriedOffsets = _subtitleOffsets.NonZero();
            if (_carry is not null) _carry = _carry with { SubtitleOffsets = carriedOffsets.Count > 0 ? carriedOffsets : null };
            AppLog.Info($"retry ({why}): from {Fmt(start)}, audio {_carry?.Audio?.Label ?? "ranked"}, subtitles " +
                $"{(_carry is null ? "by the rule" : $"{_carry.Subtitle?.Label ?? "off"}{(_carry.SubtitleExplicit ? " (picked)" : " (the rule)")}")}" +
                $"{(carriedOffsets.Count > 0 ? $", subtitle offsets {string.Join(", ", carriedOffsets.Select(e => $"{e.Key} {SyncText.SignedMs(e.Value)} ms"))}" : "")}");

            ClosePanel("retry");
            _ = _audioCycle.TakePending(null); // a queued A press belonged to the old pipeline
            // 1. The old pipeline: unsubscribed (from here on its queued callbacks find it is no longer current), off the
            // player, then disposed on a worker (disposing waits briefly for the pump thread).
            if (old is not null)
            {
                old.Unsubscribe();
                try { _player.Source = null; }
                catch (Exception ex) { AppLog.Warn($"retry: clearing the player's source failed: {ex.Message}"); }
                await Task.Run(old.Dispose);
                AppLog.Info("retry: the old pipeline is disposed");
            }
            // A launch handed over meanwhile replaced the item: its slate is not this Retry's to reset.
            if (_closed || Superseded(ticket)) return;
            // 2. A clean slate: no failure, no starvation, the opening rule again, no stale subtitle line. (Retrying(true)
            // already dropped the error; the title is restored when the new pipeline attaches.)
            _skips.Release("retry");
            _status.Reset();
            _resume?.OnRetry(); // the one unfreeze of the resume tracker (the failed item's own Playing never does)
            _statusOverlay.Reset();
            _screen.Reopening();
            // The opening phase starts again; its line stays under the reconnecting card, which is the wait's line until the
            // new pipeline attaches (the second then counts again: see ScreenModel.Retrying).
            _screen.OpenStarted();
            _playedOnce = false;
            _subtitleOverlay.Show(null);
            HidePicture();
            ResetChapters(); // a new hint for the new pipeline; the ticks come back once its item has opened
            // 3. The new pipeline, from the start.
            await OpenAsync(launch, ticket, start, _carry);
        }
        catch (Exception ex)
        {
            AppLog.Error($"retry failed: {ex}");
            if (Superseded(ticket)) return;
            _retryPoint.Capture(_retryPoint.Epoch, null, null, TimeSpan.Zero); // keeps this Retry's start for the next one
            ShowError(ErrorMessages.Unexpected);
        }
        finally
        {
            // A newer open (a replacement) owns these once it has taken over.
            if (_tickets.IsLatest(ticket))
            {
                _opening = false;
                // Attach or a new error has ended the reconnecting state already; this only makes sure Retry never stays disabled.
                _screen.Retrying(false);
            }
        }
    }

    /// <summary>
    /// A pending start's item has opened (queued from MediaOpened): a Retry's, or a resumed first open's. The position is set
    /// to the start, then Play. Not <c>new MediaPlaybackItem(media, start)</c>: that trims the item, so the player's positions
    /// (the bar, the skips, seeking back before the start) would count from the start. Media Foundation may already have
    /// prerolled the frame at 0. A resume also starts the Home window and shows the notice; a Retry's start is neither a
    /// resume nor a user seek.
    /// </summary>
    void PlayPending(PendingStart pending)
    {
        if (!ReferenceEquals(_pendingStart, pending) || !IsCurrent(pending.Pipeline)) return;
        _pendingStart = null;
        var what = pending.Resume ? "resume" : "retry";
        try
        {
            if (pending.Start > TimeSpan.Zero && pending.Pipeline.Source.Mss.CanSeek)
            {
                AppLog.Info($"{what}: opened, starting at {Fmt(pending.Start)}");
                // Through the coalescer, so the start seek is the one in flight: a scrub while it stalls retargets it (the
                // source moves only the seek the coalescer expects) instead of queueing a second seek behind it.
                SeekTo(pending.Start, what);
                if (pending.Resume) Resumed(pending.Start);
            }
            else
            {
                _retryPoint.StartLanded(); // no seek to wait for
                ResumeLanded(); // nor for the tracker: playback is where it says
                AppLog.Info($"{what}: opened, starting from the beginning{(pending.Start > TimeSpan.Zero ? " (the source can't seek)" : "")}");
            }
            RequestPlay();
        }
        catch (Exception ex)
        {
            AppLog.Warn($"{what}: starting playback failed: {ex.Message}");
        }
    }

    /// <summary>A Retry's (or a resumed first open's) pipeline and where it starts, until its item has opened.</summary>
    sealed record PendingStart(MediaPipeline Pipeline, TimeSpan Start, bool Resume);

    /// <summary>The next episode in the folder (design M6 "Up next"): its full path, season and first episode.</summary>
    sealed record NextUp(string Path, int Season, int Episode);

    // ---- Resume (design M5 "Resume") ----

    /// <summary>
    /// On the first open: whether the identity was known in time (<see cref="Decided"/>), where to start, and (M9) the
    /// entry's subtitle offsets, which the UI thread loads and re-times after the pipeline attaches (pre-flight F23).
    /// </summary>
    readonly record struct ResumeDecision(bool Decided, TimeSpan? Start, IReadOnlyDictionary<string, TimeSpan>? SubtitleOffsets = null);

    /// <summary>
    /// On the worker that opened the item's first pipeline: if the local name has already arrived, the key (that name and the
    /// media's length) is given to the item's <paramref name="tracker"/> and the store says where to start. Never throws.
    /// </summary>
    ResumeDecision DecideResume(ResumeTracker? tracker, MediaPipeline pipeline, Task<string?> localName)
    {
        if (tracker is null || !localName.IsCompleted) return new(false, null);
        try
        {
            var key = ResumeKey.TryCreate(localName.IsCompletedSuccessfully ? localName.Result : null, pipeline.ContentLength);
            if (key is null)
            {
                AppLog.Info($"resume: no identity (file name {(localName.IsCompletedSuccessfully && localName.Result is not null ? "known" : "unknown")}, " +
                    $"length {(pipeline.ContentLength is null ? "unknown" : "known")}); nothing is resumed or saved");
                return new(true, null);
            }
            var start = tracker.StartFor(key);
            AppLog.Info(start is { } s ? $"resume: opening at {Clock(s)}" : "resume: identity known, no saved point to resume");
            return new(true, start, _services.Resume.Get(key)?.SubtitleOffsets);
        }
        catch (Exception ex)
        {
            AppLog.Warn($"resume: not decided: {ex.GetType().Name}: {ex.Message}");
            return new(true, null);
        }
    }

    /// <summary>
    /// The first open played from 0 because the local name was still on its way (a slow or stalled Stremio server): once
    /// it arrives and the item has opened, on a worker, the tracker is given the key; if that is within 30 s of the opening
    /// and no user seek came first, it jumps once to the saved point (on the UI thread). Nothing once a later launch has
    /// replaced the item (its <paramref name="tracker"/> is no longer the window's). Never throws.
    /// </summary>
    void WatchLateIdentity(ResumeTracker tracker, TaskCompletionSource firstOpened, MediaPipeline pipeline, Task<string?> localName)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                var name = await localName.ConfigureAwait(false);
                await firstOpened.Task.ConfigureAwait(false);
                if (_closed) return;
                if (!ReferenceEquals(_resume, tracker))
                {
                    AppLog.Info("resume: identity arrived for an item a later launch replaced; ignored");
                    return;
                }
                var key = ResumeKey.TryCreate(name, pipeline.ContentLength);
                if (key is null)
                {
                    AppLog.Info("resume: no identity arrived (file name or length unknown); nothing is resumed or saved");
                    return;
                }
                // M9: the subtitle offsets need their own read, jump or not (spec B1); merged on the UI thread, into the item's
                // book and the window's pipeline (a Retry may have replaced this one).
                var storedOffsets = _services.Resume.Get(key)?.SubtitleOffsets ?? new Dictionary<string, TimeSpan>();
                _ui.TryEnqueue(() => MergeLateSubtitleOffsets(tracker, key, storedOffsets));
                if (!IsCurrent(pipeline))
                {
                    tracker.StartFor(key); // a Retry replaced the item: the same media, so its saves use this key; no jump
                    AppLog.Info("resume: identity arrived after a Retry; saves use it, no jump");
                    return;
                }
                // Read first: a user seek between the tracker's answer and the jump on the UI thread still wins.
                int userSeeks = Volatile.Read(ref _userSeeks);
                if (tracker.OnLateIdentity(key) is not { } start)
                {
                    AppLog.Info("resume: identity arrived late; no jump (no saved point, past 30 s, or a seek came first)");
                    return;
                }
                AppLog.Info($"resume: identity arrived late, jumping to {Clock(start)}");
                _ui.TryEnqueue(() => ApplyLateResume(pipeline, start, userSeeks));
            }
            catch (Exception ex)
            {
                AppLog.Warn($"resume: late identity failed: {ex.GetType().Name}: {ex.Message}");
            }
        });
    }

    /// <summary>
    /// A skip, a scrub or Watch again (UI thread): it ends the Home window and any late jump. Not the resume seek, Home's,
    /// or a Retry's start.
    /// </summary>
    void UserSeek()
    {
        Interlocked.Increment(ref _userSeeks);
        _resume?.OnUserSeek();
        _chapterHint.Clear(); // M9: any other user seek ends a chapter jump's hint (a chapter jump sets its own after this)
    }

    /// <summary>The late identity's jump (UI thread): only if the item is still the window's and nothing else started.</summary>
    void ApplyLateResume(MediaPipeline pipeline, TimeSpan start, int userSeeks)
    {
        if (_closed) return;
        if (Volatile.Read(ref _userSeeks) != userSeeks)
        {
            AppLog.Info("resume: the late jump is dropped (a seek came first)");
            return;
        }
        if (!IsCurrent(pipeline) || _pendingStart is not null || !pipeline.Source.Mss.CanSeek)
        {
            AppLog.Info("resume: the late jump is dropped (the item changed or can't seek)");
            return;
        }
        // A resync in flight (M9) is no user seek: the jump retargets it, or queues behind it once its start is taken.
        if (!_skips.LateJumpMayGo)
        {
            AppLog.Info("resume: the late jump is dropped (a seek is in flight)");
            return;
        }
        _chapterHint.Clear(); // the late resume jump is no UserSeek: it clears the chapter hint itself
        SeekTo(start, "resume");
        Resumed(start);
    }

    /// <summary>
    /// An item's playback started (UI thread): when its chosen audio is E-AC-3 Atmos playing as PCM (Dolby's decoder is
    /// missing), the notice says how to get the objects, once per install (design M6 "Hardening"). Never in a check mode.
    /// Another notice on screen (a resume's "Resumed from") wins: the hint waits for a later item rather than replace it or
    /// be replaced unseen. The flag is saved once shown; this process never shows it twice, even if the save failed.
    /// </summary>
    void ShowDolbyHintOnce()
    {
        if (_closed || _dolbyHintDone || _launch is not { IsCheckMode: false } || _env is not { } env) return;
        if (!Notices.ShowsDolbyDecoderHint(_pipeline?.Selection.Audio, env.DolbyDecoderPresent, alreadyShown: false)) return;
        if (_services.FirstRun.Load().DolbyHintShown)
        {
            _dolbyHintDone = true;
            return;
        }
        if (_screen.State.Notice is not null)
        {
            AppLog.Info("dolby hint: another notice is showing, left for a later item");
            return;
        }
        _dolbyHintDone = true;
        _screen.ShowNotice(Notices.DolbyDecoderHint);
        AppLog.Info("dolby hint: E-AC-3 Atmos plays as PCM (no Dolby decoder), hint shown");
        if (!_services.FirstRun.SetDolbyHintShown()) AppLog.Warn("dolby hint: the shown flag was not saved (it may show again next launch)");
    }

    /// <summary>The resume seek is set (UI thread): the Home window starts, and the 3 s notice shows.</summary>
    void Resumed(TimeSpan start)
    {
        _resume?.OnResumed();
        TimeSpan duration = TimeSpan.Zero;
        try { duration = _player.PlaybackSession.NaturalDuration; }
        catch (Exception ex) { AppLog.Warn($"resume: reading the duration failed: {ex.Message}"); }
        var notice = Notices.Resumed(start, duration);
        _screen.ShowNotice(notice, Notices.ResumedLife);
        AppLog.Info($"resume: notice \"{notice}\" for {Notices.ResumedLife.TotalSeconds:0} s");
    }

    /// <summary>
    /// A resumed open's start seek landed (or no landing will come): from now on Playing reaches the tracker, and if
    /// playback is already Playing it is told now. Any thread.
    /// </summary>
    void ResumeLanded()
    {
        bool playing;
        lock (_resumeGate)
        {
            if (!_resumeLandPending) return;
            _resumeLandPending = false;
            playing = _isPlaying;
        }
        if (playing) _resume?.OnPlaying();
    }

    /// <summary>The player's Playing state, for the tracker (any thread): held back while a resume seek is still landing.</summary>
    void ResumePlayingChanged(bool playing)
    {
        bool tell;
        lock (_resumeGate)
        {
            _isPlaying = playing;
            tell = playing && !_resumeLandPending;
        }
        if (tell) _resume?.OnPlaying();
    }

    /// <summary>h:mm:ss, as the log quotes a resume point.</summary>
    static string Clock(TimeSpan t) => t.ToString(@"h\:mm\:ss");

    /// <summary>
    /// The source failed (its state, its end, or already so when attached): freezes the resume tracker with the bar's last good
    /// times, then records where a Retry starts. Idempotent per failure. No file I/O here (the source may hold a lock).
    /// </summary>
    void OnSourceFailedSignal(MediaPipeline pipeline, string why)
    {
        // Synchronous and first: read the bar's times and freeze the tracker before anything can save the jumped position;
        // only the store write of the last good point goes to a worker (the source may hold a lock here).
        if (_resume is { } tracker && tracker.OnSourceFailed(ShownTimes()) is { } write) _ = Task.Run(write);
        CaptureRetryStart(pipeline.RetryEpoch, why); // before the release, which drops a seek's target
    }

    /// <summary>
    /// The first error of a failure (the source's, Media Foundation's, on any thread): records where a Retry starts, before
    /// the skips are released (which drops a seek's target). No file I/O here (the source may hold a lock).
    /// </summary>
    void CaptureRetryStart(int epoch, string why)
    {
        TimeSpan position = TimeSpan.Zero;
        try { position = _player.PlaybackSession.Position; }
        catch (Exception ex) { LogLater($"retry: reading the position failed ({why}): {ex.Message}"); }
        var queued = _skips.Queued;
        // A resumed open that fails before its start seek is set retries from the resume point, not from 0.
        var inFlight = _skips.InFlight ?? _pendingStart?.Start;
        if (_retryPoint.Capture(epoch, queued, inFlight, position))
            LogLater($"retry: start recorded ({why}): queued skip {(queued is { } q ? Fmt(q) : "none")}, seek in flight " +
                $"{(inFlight is { } f ? Fmt(f) : "none")}, position {Fmt(position)}");
    }

    // ---- What's playing (design M5 "Knowing what's playing", "The cards with a title") ----

    /// <summary>
    /// The title chain's steps 1-2 for <paramref name="source"/>, on a worker (a Stremio URL asks its local server for
    /// <c>stats.json</c>); never for an HLS or DASH address, which is refused before any request. Never throws.
    /// </summary>
    Task<string?> StartLocalName(string source) =>
        AdaptiveStreams.IsAdaptive(source, null)
            ? Task.FromResult<string?>(null)
            : Task.Run(() => _services.Titles.LocalFileNameAsync(source, _titleLookup.Token));

    /// <summary>
    /// Once a pipeline is attached and nothing is identified yet: on a worker, the file name (the local steps, else the first
    /// response's Content-Disposition name, else the container title), then Cinemeta through its cache (no confident match:
    /// the cleaned file name). The answer reaches the cards on the UI thread only while <paramref name="pipeline"/> is still
    /// the window's; playback never waits for it. Not in the overlay check, whose title phase shows an invented title.
    /// </summary>
    void IdentifyTitle(MediaPipeline pipeline, LaunchArgs launch, Task<string?> localName)
    {
        if (_title is not null || launch is not { OverlayCheck: false, Source: { } source }) return;
        var token = _titleLookup.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                var local = await localName.ConfigureAwait(false);
                var (name, step) = TitleChain.PickWithStep(
                    source, local, pipeline.FirstResponse?.FileName, pipeline.Source.ContainerTitle);
                if (name is null)
                {
                    AppLog.Info("title: no file name from any step; the cards show no title");
                    return;
                }
                AppLog.Info($"title: file name from {TitleChain.Describe(step)}");
                // All of it here, off the UI thread: the cache's file is read before the lookup's first await.
#if DEBUG
                // A dev script run never touches the owner's Cinemeta cache (nor the network): the cleaned file name.
                var found = DevScriptSet
                    ? new IdentifiedTitle(TitleInfo.FromRelease(ReleaseName.Parse(name)), FromCinemeta: false)
                    : await TitleIdentifier.ResolveAsync(name, _services.Cinemeta, token).ConfigureAwait(false);
#else
                var found = await TitleIdentifier.ResolveAsync(name, _services.Cinemeta, token).ConfigureAwait(false);
#endif
                if (found is null || token.IsCancellationRequested) return;
                AppLog.Info(found.FromCinemeta ? "title: cinemeta match" : "title: no confident match (the cleaned file name)");
                if (string.IsNullOrWhiteSpace(found.Info.Title)) return;
                _ui.TryEnqueue(() =>
                {
                    if (!IsCurrent(pipeline) || _title is not null) return;
                    _title = found.Info;
                    _match = found.Match; // the series' episode names: the Finished card's "Up next" name
                    AppLog.Info($"title: on the cards{ScreenView.DescribeTitle(found.Info)}");
                    _view.Refresh(); // a paused or Finished card showing now is redrawn with it
                    RefreshMediaControls(); // the flyout's title
                });
            }
            catch (Exception ex)
            {
                // Never surfaces beyond the log (a parse or lookup bug must not touch playback).
                AppLog.Warn($"title: not identified: {ex.GetType().Name}: {ex.Message}");
            }
        });
    }

    /// <summary>Whether <paramref name="pipeline"/> is still the window's (a queued callback from a replaced one does nothing).</summary>
    bool IsCurrent(MediaPipeline pipeline) => !_closed && ReferenceEquals(_pipeline, pipeline);

    /// <summary>
    /// Makes an opened pipeline the window's (UI thread): subscribes to its source, catches up on what happened before the
    /// subscription, and wires the subtitle line to its router (not in the overlay check).
    /// </summary>
    void Attach(MediaPipeline pipeline, bool overlayCheck)
    {
        // First: a Retry's reconnecting card goes (Retry enabled again). An error caught up on below stays.
        _screen.Retrying(false);
        Title = "Marquee";
        _pipeline = pipeline;
        var source = pipeline.Source;
        // Every handler first checks that its pipeline is still the window's: an event raised just before a Retry swapped
        // the pipeline must not reach the new one's status, skips or router.
        bool Current() => IsCurrent(pipeline);
        // The Core's lines, split into normal and detailed (per sample request, repeated stalls) per pipeline.
        var coreLines = new AppLog.CoreLines();
        pipeline.Subscribe(new SourceHandlers(
            Log: coreLines.Log,
            SourceStateChanged: state =>
            {
                if (!Current()) return;
                _status.OnSourceState(state);
                // The earliest failure signal (for an HTTP source strictly before the pump ends the streams, so before Media
                // Foundation can jump the position to the duration): freeze the resume tracker with the bar's last good times,
                // and record where a Retry starts.
                if (state is Marquee.Core.IO.SourceState.Failed) OnSourceFailedSignal(pipeline, "the source state failed");
            },
            // A sample request waiting on the pump or a seek in progress; the 1 s rule is in the model.
            StarvationChanged: s =>
            {
                if (!Current()) return;
                _status.OnStarvation(s);
                // Raised under the source's starvation lock on a Media Foundation thread: no file I/O here.
                LogLater($"starvation: {(s ? "on" : "off")}");
            },
            SeekLanded: (target, actual, readTo) =>
            {
                if (Current()) OnSeekLanded(pipeline, target, actual, readTo);
            },
            SeekFailed: requested =>
            {
                if (Current()) OnSeekFailed(pipeline, requested);
            },
            AudioSwitched: track =>
            {
                if (Current()) OnAudioSwitched(track);
            },
            Ended: (reason, detail) =>
            {
                if (!Current()) return;
                if (reason == EndReason.SourceFailed)
                {
                    OnSourceFailedSignal(pipeline, "the source failed"); // a fallback: the state signal came first for HTTP
                    AppLog.Error($"source failed: {detail}"); // raw detail: log only
                    _skips.Release("the source failed");
                }
                _status.OnEnded(reason, detail); // a MediaEnded from now on is no end
            }));
        _status.OnStarvation(source.IsStarved);
        // Both can have happened before we subscribed: they are not replayed.
        _status.OnSourceState(source.SourceState);
        if (source.SourceState is Marquee.Core.IO.SourceState.Failed)
            OnSourceFailedSignal(pipeline, "the source had failed before it was attached (state)");
        if (source.EndedWith is { } ended)
        {
            if (ended == EndReason.SourceFailed) OnSourceFailedSignal(pipeline, "the source had failed before it was attached");
            _status.OnEnded(ended, source.EndDetail);
        }
        AppLog.Info($"streams: video={Describe(source.Video)} audio={Describe(source.Audio)}");

        // The initial subtitle pick (the panel switches it with CueRouter.Show).
        var selection = pipeline.Selection;
        if (overlayCheck)
        {
            // The overlay check ties a DV dropout to exactly one overlay kind: real subtitles stay off for the whole run.
            // The overlay is never wired to the router, so a later Show (the panel) can't draw them either.
            pipeline.Router.Show(null);
            AppLog.Info($"subtitles: subtitle tracks={pipeline.Tracks.Subtitles.Count} unsupported subtitle streams={pipeline.Tracks.UnsupportedSubtitleCount} " +
                $"off (overlay check; the pick would be {selection.Subtitle?.Label ?? "off"})");
        }
        else
        {
            pipeline.ShowSubtitlesWith(_subtitleOverlay.Show);
            pipeline.ShowPicturesWith(shown => ShowPicture(pipeline, shown), id => OnPictureImagesArrived(pipeline, id));
            pipeline.Router.Show(selection.Subtitle?.StreamIndex);
            AppLog.Info($"subtitles: subtitle tracks={pipeline.Tracks.Subtitles.Count} unsupported subtitle streams={pipeline.Tracks.UnsupportedSubtitleCount} " +
                $"initial={selection.Subtitle?.Label ?? "off"} (audio {source.SelectedAudio?.Label ?? "none"})");
        }
        AppLog.Info($"subtitles: picture tracks={pipeline.Tracks.Subtitles.Count(t => t.IsPicture)}");
    }

    /// <summary>
    /// The router's picture changed (UI thread): its event's images from the pipeline's store, drawn by the picture overlay in
    /// the window's current <see cref="PictureFrame"/>, or nothing for null (a clear, an exit, a seek, another track). An
    /// event whose images are not in the store (dropped by its cap, or not back yet) draws nothing.
    /// </summary>
    void ShowPicture(MediaPipeline pipeline, ShownPicture? shown)
    {
        if (!IsCurrent(pipeline)) return;
        var overlay = _view.Pictures;
        if (shown is not { } s)
        {
            overlay.Show(0, null, null);
            NotePictureHidden();
            return;
        }
        if (!pipeline.Source.Pictures.TryGet(s.PictureId, out var picture))
        {
            overlay.Show(0, null, null);
            AppLog.Detail($"picture: event {s.PictureId} stream {s.StreamIndex} has no images in the store");
            NotePictureHidden();
            return;
        }
        var frame = CurrentPictureFrame();
        overlay.Show(s.PictureId, picture, frame);
        _pictureStream = s.StreamIndex;
        if (!AppLog.Detailed) return;
        if (frame is null)
        {
            // Drawn by PlacePicture once the window and the video have a size (its re-placed line).
            AppLog.Detail($"picture: held event {s.PictureId} stream {s.StreamIndex} (no video size yet)");
            return;
        }
        // The cue timeline's start: an event that began before the origin entered at 0.
        var start = picture.Start < TimeSpan.Zero ? TimeSpan.Zero : picture.Start;
        AppLog.Detail(string.Create(CultureInfo.InvariantCulture,
            $"picture: shown event {s.PictureId} stream {s.StreamIndex} at {start.TotalSeconds:0.###} s: ") +
            DescribePlaced(overlay.Placed, frame.Value));
    }

    /// <summary>
    /// Re-places the picture the overlay holds for the window as it is now (UI thread): the window's size, full screen, the
    /// monitor, the video's size and the bar just drawn. A held event (no video size before) is drawn here. Logs a detail
    /// line when the images moved (so a resize's many size changes write one line per new place), and on every bar change
    /// (<paramref name="forTheBar"/>), moved or not.
    /// </summary>
    void PlacePicture(bool forTheBar)
    {
        if (_closed) return;
        var overlay = _view.Pictures;
        if (overlay.Id is not { } id) return;
        var before = overlay.Placed;
        var frame = CurrentPictureFrame();
        overlay.Place(frame);
        if (frame is not { } f || overlay.Placed.Count == 0) return;
        bool moved = !overlay.Placed.SequenceEqual(before);
        if (!moved && !forTheBar) return;
        AppLog.Detail($"picture: re-placed event {id}{(forTheBar ? $" for the bar ({(_view.BarShown ? "shown" : "hidden")}" +
            $"{(moved ? "" : ", unmoved")})" : "")}: {DescribePlaced(overlay.Placed, f)}");
    }

    /// <summary>
    /// The images' late arrival in the store (UI thread, the pipeline still current): the router's picture is this event and
    /// the overlay doesn't hold it (its images were not in the store when its cue entered), so it is drawn now.
    /// </summary>
    void OnPictureImagesArrived(MediaPipeline pipeline, long id)
    {
        if (!IsCurrent(pipeline) || pipeline.Router.Picture is not { } shown || shown.PictureId != id) return;
        if (_view.Pictures.IsShowing(id)) return;
        ShowPicture(pipeline, shown);
        if (_view.Pictures.IsShowing(id)) AppLog.Detail($"picture: images arrived for event {id}, drawn late");
    }

    /// <summary>For the log: the placed host rectangles (DIPs, <c>0.##</c>), the host's size and the bar's lift height.</summary>
    static string DescribePlaced(IReadOnlyList<PixelRect> placed, PictureFrame frame)
    {
        var rects = string.Join("; ", placed.Select(r => string.Create(CultureInfo.InvariantCulture,
            $"{r.X:0.##},{r.Y:0.##},{r.Width:0.##},{r.Height:0.##}")));
        return string.Create(CultureInfo.InvariantCulture,
            $"{placed.Count} image(s) [{rects}] in host {frame.HostWidth:0.##}x{frame.HostHeight:0.##}, bar {frame.BarHeight:0.##}");
    }

    /// <summary>Logs the clear of the picture that was drawn, if one was (UI thread).</summary>
    void NotePictureHidden()
    {
        if (_pictureStream is not { } stream) return;
        _pictureStream = null;
        AppLog.Detail($"picture: cleared (stream {stream})");
    }

    /// <summary>Hides the picture subtitle for a new item or a Retry (the old router can no longer clear it). UI thread.</summary>
    void HidePicture()
    {
        _view.Pictures.Show(0, null, null);
        _pictureStream = null;
    }

    /// <summary>
    /// Where picture subtitles go now (UI thread): the window (<c>VideoHost</c>), the picture fitted in it from the natural
    /// video size (as <see cref="PlaceVideo"/> fits it), the video's coded size, and the bar's controls height while the bar
    /// shows (else 0). Null while the window, the video or the current item has no size.
    /// </summary>
    PictureFrame? CurrentPictureFrame()
    {
        if (_pipeline?.Source.Video is not { } video) return null;
        double hostWidth = VideoHost.ActualWidth, hostHeight = VideoHost.ActualHeight;
        double naturalWidth, naturalHeight;
        try
        {
            var session = _player.PlaybackSession;
            naturalWidth = session.NaturalVideoWidth;
            naturalHeight = session.NaturalVideoHeight;
        }
        catch (Exception ex)
        {
            AppLog.Warn($"picture placement: reading the video size failed: {ex.Message}");
            return null;
        }
        if (PicturePlacement.PictureRect(hostWidth, hostHeight, naturalWidth, naturalHeight) is not { } picture) return null;
        // The bar as the view last drew it, so the pictures lift with the bar on screen (as the subtitle line does).
        return new PictureFrame(picture, hostWidth, hostHeight, video.Width, video.Height,
            _view.BarShown ? BottomBar.ControlsHeight : 0);
    }

    /// <summary>
    /// The launch's auto-HDR rule for an item (UI thread): <see cref="HdrSession.PrepareFor"/> before its item is set; when
    /// it switched HDR on, or HDR content finds HDR already on, wait for the display (<paramref name="ticket"/>: a newer
    /// launch ends the wait). The display configuration calls and the switch run off the UI thread (<see cref="OnHdrWorker"/>),
    /// so the window never freezes while Windows changes mode; the wait for the display stays here.
    /// </summary>
    async Task PrepareDisplayAsync(bool contentIsHdr, int ticket)
    {
        _contentIsHdr = contentIsHdr;
        _hdrMonitor = MonitorFromWindow(_hwnd, MONITOR_DEFAULTTONEAREST);
        // DisplayInformation is the UI thread's: read before the work goes to the worker.
        var displayKind = CurrentColorKind();
        int uiThread = Environment.CurrentManagedThreadId;
        var wait = await OnHdrWorker(() =>
        {
            if (_display.TargetForWindow(_hwnd) is not { } t)
            {
                AppLog.Warn($"hdr: no display target for the window, setting left alone (contentIsHdr={contentIsHdr})");
                RecordHdrUserOn(null); // the stats panel's Colour row reads "Windows HDR —"
                return false;
            }
            _hdrTarget = t;
            // Read before PrepareFor (which may switch it or restore this session's switch): whether the user's own HDR is on,
            // for the stats panel's Colour row.
            bool enabled = _display.IsHdrEnabled(t);
            RecordHdrUserOn(enabled && !_hdr.SwitchedOn);
            AppLog.Info($"hdr: target={t} supported={_display.IsHdrSupported(t)} enabled={enabled} " +
                $"contentIsHdr={contentIsHdr} displayKind={displayKind} " +
                $"(worker thread {Environment.CurrentManagedThreadId}, UI thread {uiThread})");
            var stableId = _display.StableId(t);
            AppLog.Info($"hdr: stableId={stableId ?? "none"} resolvesBack={(stableId is null ? "n/a" : (_display.Resolve(stableId) == t).ToString())}");
            var switched = _hdr.PrepareFor(t, contentIsHdr);
            // Also when HDR is already on: a newer launch may have ended the previous item's wait before the display
            // reported HDR (the switch was that item's, so PrepareFor now finds HDR on and returns false). In the steady
            // state the wait returns at once, since the window's display already reports HDR.
            return switched || (contentIsHdr && _display.IsHdrEnabled(t));
        });
        if (wait && !_closed) await WaitForHdrAsync(ticket);
    }

    /// <summary>
    /// Runs auto-HDR work on the thread pool, after all the HDR work queued before it (UI thread only). One at a time and in
    /// order, so a window move's <see cref="HdrSession.MoveTo"/> never overtakes an item's <see cref="HdrSession.PrepareFor"/>.
    /// The teardown's <see cref="HdrSession.Dispose"/> is not queued here: the session's own lock makes it wait for a switch
    /// in flight and restore it, and work queued after it finds the session disposed and does nothing. Never throws.
    /// </summary>
    Task<bool> OnHdrWorker(Func<bool> work)
    {
        var next = _hdrWork.ContinueWith(_ =>
        {
            try { return work(); }
            catch (Exception ex)
            {
                AppLog.Error($"hdr: display work failed: {ex}");
                return false;
            }
        }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        _hdrWork = next;
        return next;
    }

    /// <summary>
    /// Give Windows up to 3 s to report the window's display as HDR (less once a newer open took over); at once when it
    /// already does.
    /// </summary>
    async Task WaitForHdrAsync(int ticket)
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
                if (_closed || !_tickets.IsLatest(ticket)) return;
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

    /// <summary>
    /// The window changed. Full screen: the bar's button follows. Another monitor: the player takes its size, and auto-HDR
    /// restores the old monitor and prepares the new one.
    /// </summary>
    void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs e)
    {
        // F, Esc, a double-click or the bar's button: the bar's full-screen button shows what a click would do.
        if (!_closed) RefreshAwake(); // a minimise or restore changes the size or position
        if (!_closed && e.DidPresenterChange) _view.SetFullscreen(sender.Presenter.Kind == AppWindowPresenterKind.FullScreen);
        // Another monitor (resolution or scale): the one case where the video surface is resized. A no-op on the same one.
        if (!_closed && (e.DidPositionChange || e.DidSizeChange)) SizeVideoToMonitor();
        if (_closed || !(e.DidPositionChange || e.DidSizeChange) || _contentIsHdr is not { } contentIsHdr) return;
        // Every move and resize lands here: the display configuration is queried only when the monitor changed.
        var monitor = MonitorFromWindow(_hwnd, MONITOR_DEFAULTTONEAREST);
        if (monitor == _hdrMonitor) return;
        _hdrMonitor = monitor;
        _ = OnHdrWorker(() =>
        {
            if (_display.TargetForWindow(_hwnd) is not { } t || t == _hdrTarget) return false;
            _hdrTarget = t;
            RecordHdrUserOn(_display.IsHdrEnabled(t)); // the new display's own setting, before MoveTo may switch it
            _hdr.MoveTo(t, contentIsHdr);
            return true;
        });
    }

    static string Describe(StreamInfo? s) => s is null ? "none" : s.CodecName;

    void HookPlayer()
    {
        // Windows' media keys and media flyout are MediaControls' (the player's command manager is off): see the constructor.
        // Don't read BufferingProgress/DownloadProgress: they can throw E_NOINTERFACE.
        _player.MediaOpened += (s, _) =>
        {
            var ps = s.PlaybackSession;
            AppLog.Info($"MediaOpened natural={ps.NaturalVideoWidth}x{ps.NaturalVideoHeight} duration={ps.NaturalDuration} canSeek={ps.CanSeek}");
            var pipeline = _pipeline;
            pipeline?.PresentSubtitleTracks();
            // The media controls with the opened item: its status and, now that the duration is known, its timeline. The
            // opening line goes (not while a replacement has no pipeline yet: that opening was the replaced item's).
            if (pipeline is not null)
                _ui.TryEnqueue(() =>
                {
                    if (!IsCurrent(pipeline)) return;
                    _screen.Opened();
                    RefreshMediaControls();
                    ShowChapterTicks(pipeline); // M9: the duration is known now
#if DEBUG
                    DevCopyAtOpen();
#endif
                });
            // The item's first opening: a late identity's 30 s count from here. The tracker records it before the late-identity
            // worker (which awaits _firstOpened) can run, or its answer would come before the opening and be lost. Not while a
            // replacement has no pipeline yet: that opening was the replaced item's.
            if (pipeline is not null && Interlocked.Exchange(ref _openedOnce, 1) == 0)
            {
                _resume?.OnOpened();
                _firstOpened.TrySetResult();
            }
            // A Retry's or a resumed open's item: its start and Play, on the UI thread (it opened paused).
            if (_pendingStart is { } pending && ReferenceEquals(pending.Pipeline, pipeline))
                DispatcherQueue.TryEnqueue(() => PlayPending(pending));
            if (_launch is { SeekTest: true } && ps.CanSeek && ps.NaturalDuration > SeekTest.MinDuration)
            {
                var duration = ps.NaturalDuration;
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (_closed || _seekTest is not null || pipeline is null) return;
                    _seekTest = new SeekTest(this, _player, pipeline.Source, DispatcherQueue, duration);
                    _seekTest.Start();
                });
            }
            else if (_launch is { SeekTest: true })
                AppLog.Warn("seek test: not started (source can't seek or is too short)");
            if (_launch is { VolumeCheck: true })
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (_closed || _volumeCheck is not null) return;
                    _volumeCheck = new VolumeCheck(this, _player, DispatcherQueue);
                    _volumeCheck.Start();
                });
            }
        };
        _player.MediaFailed += (_, e) =>
        {
            // Only for the current pipeline's item: a failure of an item a Retry is replacing must not record a start, release
            // the new pipeline's skips, or bring the error card back over the recovered playback.
            if (_onPlayer is not { } onPlayer || !IsCurrent(onPlayer))
            {
                AppLog.Warn($"MediaFailed for a replaced item, ignored: error={e.Error} hr=0x{e.ExtendedErrorCode?.HResult:X8}");
                return;
            }
            _seekTest?.Abort("MediaFailed");
            CaptureRetryStart(onPlayer.RetryEpoch, "MediaFailed"); // before the release, which drops a seek's target
            _skips.Release("MediaFailed");
            AppLog.Error($"MediaFailed error={e.Error} hr=0x{e.ExtendedErrorCode?.HResult:X8} msg={e.ErrorMessage}");
            // The raw HRESULT text stays in the log. The model shows this after a second, unless a clean source error (which
            // usually follows within moments) replaces it first.
            _screen.OnPlayerError(FailedBeforeOpenLine($"MediaFailed hr=0x{e.ExtendedErrorCode?.HResult:X8}") ?? "Playback failed");
        };
        _player.MediaEnded += (_, _) =>
        {
            // Only for the current pipeline's item, as MediaFailed: a replaced item's end must not show the end card or
            // clear the new item's resume entry.
            if (_onPlayer is not { } onPlayer || !IsCurrent(onPlayer))
            {
                AppLog.Warn("MediaEnded for a replaced item, ignored");
                return;
            }
            _seekTest?.Abort("MediaEnded");
            // An end after a source failure is not an end (at the give-up Media Foundation can report one with the position at
            // the duration): no Finished card, the resume point stays, the error card stays.
            bool sourceFailed = onPlayer.Source.EndedWith == EndReason.SourceFailed;
            // Last fallback: no earlier signal reached the tracker. Freeze it now, with no live read (the position may have
            // jumped); whatever the store holds stays.
            if (sourceFailed) _resume?.OnSourceFailed(null);
            if (!_status.OnMediaEnded(sourceFailed))
            {
                AppLog.Warn("MediaEnded after a source failure: not an end, the error card and the resume point stay");
                return;
            }
            AppLog.Info("MediaEnded");
            _screen.OnEnded(); // the Finished card (the status above already dropped its held Play; the screen drops its own)
            _ui.TryEnqueue(() => StartUpdateCheck("Finished card")); // M10: a calm moment (this is a Media Foundation thread)
            // The end clears the item's resume entry (a file write: on a worker).
            if (_resume is { } tracker) _ = Task.Run(tracker.OnEnded);
        };
        var session = _player.PlaybackSession;
        session.PlaybackStateChanged += (s, _) =>
        {
            AppLog.Info($"state={s.PlaybackState} pos={s.Position:hh\\:mm\\:ss\\.f}");
            // Both tell a held Play (the player reports Paused until a start waiting on the network lands; Playing ends
            // it) from a pause. The model also tells the opening's own Paused (before the first Playing) from the user's.
            _status.OnPaused(s.PlaybackState == MediaPlaybackState.Paused);
            _screen.SetPaused(s.PlaybackState == MediaPlaybackState.Paused);
            if (s.PlaybackState == MediaPlaybackState.Playing) _status.OnPlaying();
            // Resume (on this Media Foundation thread, never the UI's): Playing starts the 30 s saves, once a resume seek has
            // landed; a pause saves now (nothing before playback has started: the tracker ignores it).
            ResumePlayingChanged(s.PlaybackState == MediaPlaybackState.Playing);
            if (s.PlaybackState == MediaPlaybackState.Paused) _resume?.OnPaused();
            if (s.PlaybackState == MediaPlaybackState.Playing)
            {
                _screen.OnPlaying(); // Watch again: the Finished card stays until now
                _skips.OnPlaying(); // a switch picked while paused starts its timeout now
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (_closed || _playedOnce) return;
                    _playedOnce = true;
                    AppLog.Info("panel: playback has started, audio picks are taken from now on");
                    ApplyPendingAudio();
                    RefreshPanel();
                    ShowDolbyHintOnce();
                    StartUpdateCheck("first Playing"); // M10: a background check shows nothing, so playback is a calm moment for it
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

    /// <summary>A failure's friendly line goes to the screen model (the error card; the view also puts it in the title).</summary>
    void ShowError(string message) => _screen.OnSourceError(message);

    /// <summary>
    /// A playback failure's line (the source's or Media Foundation's). A local item that fails before its first
    /// <c>MediaOpened</c> never opened, so a Retry can't make it play: it reads <see cref="ErrorMessages.CantOpenFile"/> with no
    /// Retry (planner ruling). After the item opened, the failure keeps its own line and Retry.
    /// </summary>
    void ShowPlaybackError(string message) => ShowError(FailedBeforeOpenLine($"source failed: {message}") ?? message);

    /// <summary>
    /// For a failure now: <see cref="ErrorMessages.CantOpenFile"/> (and no Retry from here on) when the current item is a local
    /// file that has not yet had its <c>MediaOpened</c>; otherwise null. Logs the reason once per failure. Called on the UI
    /// thread (a source failure) and on a Media Foundation thread (MediaFailed), so <c>_noRetry</c> is read and written with
    /// <see cref="Volatile"/> here.
    /// </summary>
    string? FailedBeforeOpenLine(string reason)
    {
        if (_launch?.Source is not { } source || !LocalSource.IsLocal(source) || Volatile.Read(ref _openedOnce) != 0) return null;
        if (!Volatile.Read(ref _noRetry))
            AppLog.Info($"open: the file isn't playable media (failed before it opened): {reason}");
        Volatile.Write(ref _noRetry, true);
        return ErrorMessages.CantOpenFile;
    }

    void OnClosed(object sender, WindowEventArgs args)
    {
        // Where playback is, read while the window still answers (the close save below runs once it no longer does).
        if (_resume is not null && ShownTimes() is { } times) _closeTimes = Tuple.Create(times.Position, times.Duration);
        _closed = true;
        // From here a redirected launch is kept for a new Marquee, never posted to this closing window.
        SingleInstance.BeginClosing();
        AppLog.Info("window closed");
        // Restore first, so a teardown that hangs or throws can't leave HDR on. Runs even when playback never started;
        // Dispose also blocks any later switch. Each step is guarded so one failure can't skip the rest.
        Teardown("hdr session dispose", _hdr.Dispose);
        // On the UI thread, the request's own; the screen's later changes no longer reach it.
        Teardown("display awake release", () =>
        {
            _screen.Changed -= QueueAwakeRefresh;
            _view.TimelineTick -= RefreshAwake;
            _saverGuard?.Dispose();
            _awake.Close();
        });
        // The final resume save (on the UI thread, as the audio offset's save below is), then no more timer saves; before the
        // player goes. Nothing is saved if playback never started, or while a resumed open's start seek hadn't landed.
        Teardown("resume save", () =>
        {
            if (_resume is null) return;
            _resume.SaveNow();
            _resume.Dispose();
        });
        // An audio offset change still settling (or settled with its UI step still queued) is saved now; no resync.
        Teardown("audio sync save", () => FlushAudioSync("close"));
        // The re-times stop first (a run in progress ends after its chunk, saving nothing), so none ends after the flush below.
        Teardown("retime stop", () => _pipeline?.StopRetimes());
        // A subtitle offset change still settling, or settled with its save not run yet, is saved now under the item's key.
        Teardown("subtitle sync save", () => FlushSubtitleSync("close", _resume));
        Teardown("sync settle dispose", () =>
        {
            _settle.Settled -= OnSettleFired;
            _view.TimelineTick -= LogCueLead;
            _settle.Dispose();
        });
        Teardown("title lookup cancel", _titleLookup.Cancel);
        Teardown("update cancel", CancelUpdateWork); // M10: a check or a download still running stops with the window
        Teardown("overlay check stop", () => _overlayCheck?.Stop());
        Teardown("seek test stop", () => _seekTest?.Stop());
        Teardown("volume check stop", () => _volumeCheck?.Stop());
        // OLED care: no more input or scene reaches it, and its timers stop (before the screen and the stats panel go).
        Teardown("oled dispose", DisposeOled);
        // Before the player and the source go: the stats tick reads both.
        Teardown("stats stop", () =>
        {
            _statsTimer.Stop();
            _stats.Show(false);
        });
        Teardown("menu shutdown", () =>
        {
            _menu.Invoked -= OnMenuInvoked;
            _menu.Shutdown();
        });
        Teardown("panel shutdown", () =>
        {
            _panel.Picked -= OnPanelPicked;
            _skips.AudioSwitchEnded -= OnAudioSwitchHoldEnded;
            _panel.Shutdown();
        });
        Teardown("skips release", () =>
        {
            // The source's events (but its log), the cues and the subtitle line.
            _pipeline?.Unsubscribe();
            _skips.Release("window closed");
        });
        Teardown("status overlay close", _statusOverlay.Close);
        Teardown("subtitles close", _subtitleOverlay.Close);
        // The flyout clears and the media keys stop reaching Marquee; before the screen goes (its Changed refreshes them).
        Teardown("media controls dispose", () =>
        {
            if (_media is null) return;
            _screen.Changed -= QueueMediaRefresh;
            _view.TimelineTick -= UpdateMediaTimeline;
            _media.Dispose();
        });
        // Before the player goes: the view's time tick reads the playback session.
        Teardown("screen close", () =>
        {
            _view.Close();
            _screen.Dispose();
        });
        Teardown("status dispose", _status.Dispose);
        // Unbind the player from the MediaPlayerElement before disposing it. Disposing a MediaPlayer the element still
        // holds leaves the window undestroyed (still visible, Closed already raised), so the process never exits.
        Teardown("player unbind", () => Player.SetMediaPlayer(null));
        Teardown("player dispose", _player.Dispose);
        Teardown("source dispose", () => _pipeline?.Dispose());
        // Last: the instance key goes, then a launch that arrived while closing opens in a new Marquee.
        Teardown("single instance release", SingleInstance.FinishClosing);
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
