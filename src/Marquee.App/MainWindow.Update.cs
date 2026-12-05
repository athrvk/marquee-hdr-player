using Marquee.Core;
using Marquee.Core.Screen;
using Marquee.Core.Update;

namespace Marquee.App;

/// <summary>
/// The update check's surfaces (design M10 "The surfaces", "Consent and disclosure"): the check at calm moments (the ready
/// screen, an item's first Playing, the Finished card), the one-time disclosure notice, the quiet offer lines on the ready
/// screen and the Finished card, the menu's "Update to Marquee X…" item and the update card. Nothing shows over a playing film:
/// an offer found during playback waits in <see cref="_offer"/>. The card's steps: the download (progress, Cancel, Try again), the
/// install hand-over to <c>Main</c>; and at startup, the verdict on the last install, the sweep and the hand-off file.
/// <para>
/// Every check runs on a worker (<see cref="StartUpdateCheck"/>) and only its result comes back to the UI thread. Nothing here
/// runs in a check mode, or when the build never checks (<see cref="UpdateServices"/> is null). UI thread only, apart from
/// <see cref="OnScreenChangedForUpdate"/>, which only posts.
/// </para>
/// </summary>
public sealed partial class MainWindow
{
    // The pending offer (UI thread): set by a check's result, cleared only by Skip. A check that returns nothing (another one
    // running, a failure) never clears it.
    UpdateOffer? _offer;
    // "Not now" this session: the ready screen's and the Finished card's lines stay hidden; the menu item stays.
    bool _offerNotNow;
    // The face the open card shows.
    UpdateCardPhase _cardPhase;
    // The card's view (made by the screen view, as the first-run card is; shown by the model).
    readonly UpdateCard _updateCard;
    // The window's lifetime for update work (cancelled at close), and the card's download (one at a time; UI thread).
    readonly CancellationTokenSource _updateCts = new();
    DownloadRun? _download;
    // The install is under way (a kept installer being checked, or the hand-over to Main): every card pick is ignored.
    bool _installing;
    // The startup work every check waits for (the verdict, the sweep and the hand-off file), so a check never races it.
    Task _updateStartup = Task.CompletedTask;
    bool _updateCardOpen;
    // Counts the card's openings: an await that started under one card never acts on a later one.
    int _cardGeneration;
    // The disclosure was shown (seeded from the store at startup, then set in memory: never a disk read on the UI thread).
    bool _noticeShown;
    // The check was off at the first calm moment the disclosure was due: not shown, flag left unset, not asked again this session
    // (the switch is read once, not at every calm moment; turning it on is done on the setup card, which is a disclosure itself).
    bool _disclosureHeld;
    // A notice queued for the next calm moment ("Updated to Marquee X"), shown through the disclosure's gate.
    string? _updatedNotice;
    // Closes the open card when playback starts (edge-triggered: only states seen after it opened count).
    readonly UpdateCardWatch _cardWatch = new();
    // The offer last logged as shown on each surface (once per offer per surface).
    ReleaseVersion? _offerLoggedReady, _offerLoggedFinished;

    /// <summary>The card's download (UI thread): its cancel, why it was cancelled (null until then) and its progress.</summary>
    sealed class DownloadRun
    {
        public readonly CancellationTokenSource Cts = new();
        /// <summary>Set once, where the cancel happened (<c>user</c>, <c>new item</c>, <c>playback resumed</c>, <c>window closed</c>).</summary>
        public string? CancelReason;
        public int Percent;
        public bool Done;
    }

    /// <summary>The update services for this window, or null: the build never checks, or the launch is a check mode.</summary>
    UpdateServices? Updates => _launch is { IsCheckMode: true } ? null : _services.Update;

    // ---- The startup work (design "Afterwards: the verdict", "A Stremio Play during an update") ----

    /// <summary>
    /// The constructor's step, before the ready screen's check can start: the reopened copy's hand-off reads (<c>--after-update</c>),
    /// the verdict on the last install, the sweep, and the hand-off file for a launch with no source of its own, all on a worker
    /// (<see cref="UpdateStartup.RunAsync"/>). Every check waits for it. An install verdict queues "Updated to Marquee X" for the
    /// next calm moment. A launch whose arguments failed leaves the file alone: its error card shows, and the next launch with no
    /// source of its own plays the handed-off film.
    /// </summary>
    void StartUpdateStartup(LaunchArgs? launch, string? error)
    {
        if (Updates is not { } update) return;
        bool afterUpdate = launch is { AfterUpdate: true };
        var kind = error is not null ? StartupLaunch.ArgumentError
            : launch?.Source is not null ? StartupLaunch.WithSource
            : StartupLaunch.NoSource;
        var token = _updateCts.Token;
        _updateStartup = Task.Run(async () =>
        {
            try
            {
                var verdict = await UpdateStartup.RunAsync(update.Store, update.Probe, update.Handoff, update.Current, update.UpdatesDir,
                    afterUpdate, kind, PlayHandedOver, AppLog.Info, token).ConfigureAwait(false);
                if (verdict is { Kind: VerdictKind.Installed } v && ReleaseVersion.TryParse(v.Version, out var installed))
                    _ui.TryEnqueue(() => QueueUpdatedNotice(installed));
            }
            catch (Exception ex)
            {
                AppLog.Warn($"update: the startup work failed: {ex.GetType().Name}: {ex.Message}");
            }
        });
    }

    /// <summary>A source handed over during an install (any thread): it replaces what shows, as a redirected launch does.</summary>
    void PlayHandedOver(string source) => _ui.TryEnqueue(() =>
    {
        if (_closed) return;
        AppLog.Info("update: playing a source handed over during the install");
        Replace(new LaunchArgs(source, Log: false, OverlayCheck: false));
    });

    /// <summary>"Updated to Marquee X" waits for the next calm moment (UI thread); the ready screen may be one already.</summary>
    void QueueUpdatedNotice(ReleaseVersion installed)
    {
        if (_closed) return;
        _updatedNotice = UpdateText.Updated(installed);
        TryShowCalmNotices();
    }

    /// <summary>The constructor's hooks (before the ready screen or the first-run card can show).</summary>
    void InitUpdate()
    {
        _noticeShown = _services.Update?.DisclosedAtStartup ?? true;
        _updateCard.Chosen += OnUpdateChoice;
        _view.UpdateClicked += () => OpenUpdateCard("finished card");
        _view.UpdateLineShown += () => LogOfferShown(UpdateSurface.FinishedCard);
        _firstRun.UpdateCheckChanged += OnUpdateCheckChanged;
        _screen.Changed += OnScreenChangedForUpdate;
    }

    // ---- The check ----

    /// <summary>
    /// Starts a check at a calm moment (<paramref name="moment"/>: the ready screen, the first Playing, the Finished card), on
    /// a worker, after the startup work. The checker decides whether a request is due and logs why not. A result with an offer
    /// comes back to the UI thread; nothing comes back otherwise.
    /// </summary>
    void StartUpdateCheck(string moment)
    {
        if (_closed || Updates is not { } update) return;
        var startup = _updateStartup;
        var token = _updateCts.Token;
        _ = Task.Run(async () =>
        {
            UpdateOffer? offer = null;
            try
            {
                try { await startup.ConfigureAwait(false); }
                catch (Exception) { } // the startup work logs its own failure; the check still runs after it
                offer = await update.Checker.CheckAsync(update.DisclosedAtStartup, token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                AppLog.Warn($"update: the check at the {moment} failed: {ex.GetType().Name}: {ex.Message}");
            }
            if (offer is not null) _ui.TryEnqueue(() => OnUpdateOffered(offer));
        });
    }

    /// <summary>A check's offer (UI thread): it replaces the pending one, and the lines follow. An open card is left as it is.</summary>
    void OnUpdateOffered(UpdateOffer offer)
    {
        if (_closed) return;
        _offer = offer;
        RefreshOfferLines();
    }

    // ---- The disclosure (and a queued notice) at calm moments ----

    /// <summary>The screen changed (any thread): the state now goes to the UI thread, in order, for the card watch and the notices.</summary>
    void OnScreenChangedForUpdate()
    {
        if (_closed) return;
        var state = _screen.State;
        _ui.TryEnqueue(() => OnScreenChangedUi(state));
    }

    void OnScreenChangedUi(ScreenState state)
    {
        if (_closed) return;
        if (_updateCardOpen && _cardWatch.ShouldClose(state, ready: _ready is not null)) CloseUpdateCard("playback resumed");
        TryShowCalmNotices();
    }

    /// <summary>
    /// At a calm spot (the ready screen, the Paused or the Finished card, with no card of the corner and no other notice), the
    /// queued "Updated to" notice, else the one-time disclosure: shown as a calm-only notice, the flag set and saved. Another
    /// notice on screen makes it wait for the next such moment. Never while an item plays, never in a check mode. The disclosure
    /// says Marquee checks GitHub, so it never shows while the check is off: its flag stays unset (it shows once the check is on).
    /// </summary>
    void TryShowCalmNotices()
    {
        if (_closed || Updates is not { } update || ((_noticeShown || _disclosureHeld) && _updatedNotice is null)) return;
        // Not under OLED care's black cover: a consent notice must be seen. The wake's SetDark(false) raises Changed and retries.
        if (_oled.State.Dim == OledDim.Black) return;
        if (UpdateSurfaces.CalmSpot(_screen.State, ready: _ready is not null) is not { } spot) return;
        if (_updatedNotice is { } updated)
        {
            _updatedNotice = null;
            _screen.ShowCalmNotice(updated, UpdateText.UpdatedLife);
            AppLog.Info($"update: notice \"{updated}\" shown ({Describe(spot)})");
            return; // the disclosure, if due, takes the next calm moment
        }
        if (!update.Switch.InEffect())
        {
            _disclosureHeld = true;
            AppLog.Info("update: disclosure not shown (the check is off)");
            return;
        }
        _noticeShown = true;
        _screen.ShowCalmNotice(UpdateText.DisclosureNotice, UpdateText.DisclosureLife);
        AppLog.Info($"update: disclosure shown ({Describe(spot)})");
        SaveNoticeShown();
    }

    /// <summary>The first-run card just showed with the update row: that is the disclosure.</summary>
    void DiscloseOnFirstRun()
    {
        if (_noticeShown || Updates is null || !_firstRun.UpdateRowShown) return;
        _noticeShown = true;
        AppLog.Info("update: disclosure shown (first-run card)");
        SaveNoticeShown();
    }

    void SaveNoticeShown()
    {
        if (Updates is { } update && !update.Store.Change(s => s with { NoticeShown = true }))
            AppLog.Warn("update: the disclosure flag was not saved (it may show again next launch)");
    }

    static string Describe(UpdateSurface spot) => spot switch
    {
        UpdateSurface.ReadyScreen => "ready screen",
        UpdateSurface.PausedCard => "paused card",
        _ => "finished card",
    };

    // ---- The first-run card's switch ----

    /// <summary>
    /// The switch row's state for the first-run card: what is in effect (unreadable settings read off, and an "off" that could
    /// not be saved holds for this process), or null to hide the row.
    /// </summary>
    bool? UpdateSwitchState() => Updates is { } update ? update.Switch.InEffect() : null;

    /// <summary>
    /// A click on the switch: saved, or, when the save fails, the switch is redrawn to what is in effect, and an "off" holds for
    /// the rest of the process (the checker reads it through <see cref="UpdateServices.Switch"/>). Privacy fails closed.
    /// </summary>
    void OnUpdateCheckChanged(bool on)
    {
        if (_closed || Updates is not { } update) return;
        var change = update.Switch.Toggle(on);
        _firstRun.SetUpdateCheck(change.Shown);
        AppLog.Info(change.Line);
        if (change.HeldOff) AppLog.Info(UpdateSwitch.HeldOffLine);
    }

    // ---- The lines ----

    /// <summary>
    /// The offer line's words for the ready screen or the Finished card, or null: no offer, "Not now" this session, or no
    /// surface for it now (<see cref="UpdateSurfaces.OfferLineShows"/>, with <c>ready</c> meaning the ready screen exists).
    /// </summary>
    (string Text, string Link)? FinishedUpdateLine() =>
        _offer is { } o && UpdateSurfaces.OfferLineShows(_screen.State, ready: _ready is not null, _offerNotNow)
            ? (UpdateText.OfferLine(o.Version, downloaded: o.Ready is not null), UpdateText.OfferLink(downloaded: o.Ready is not null))
            : null;

    /// <summary>
    /// The lines follow the offer: the ready screen's is set (and logged) only while the ready screen is visible; the Finished
    /// card reads its own when it draws (the view refreshes).
    /// </summary>
    void RefreshOfferLines()
    {
        if (_closed) return;
        if (_ready is { IsShown: true } ready)
        {
            var line = FinishedUpdateLine();
            ready.SetUpdateLine(line?.Text, line?.Link);
            if (line is not null) LogOfferShown(UpdateSurface.ReadyScreen);
        }
        _view.Refresh();
    }

    /// <summary>"update: offer shown on …", once per offer per surface.</summary>
    void LogOfferShown(UpdateSurface surface)
    {
        if (_offer is not { } offer) return;
        if (surface == UpdateSurface.ReadyScreen)
        {
            if (_offerLoggedReady == offer.Version) return;
            _offerLoggedReady = offer.Version;
        }
        else
        {
            if (_offerLoggedFinished == offer.Version) return;
            _offerLoggedFinished = offer.Version;
        }
        AppLog.Info($"update: offer shown on {Describe(surface)}");
    }

    // ---- The card ----

    /// <summary>
    /// Opens the update card on the pending offer's first face (<paramref name="from"/>: the ready screen, the Finished card,
    /// the menu). Refused while the first-run card or the update card is open (pre-flight U6). It takes the ready screen's
    /// place, as the first-run card does, and the watch closes it when playback starts.
    /// </summary>
    void OpenUpdateCard(string from)
    {
        if (_closed || Updates is null) return;
        if (_offer is not { } offer)
        {
            AppLog.Info($"update: card not opened ({from}): no offer");
            return;
        }
        if (_firstRunOpen || _updateCardOpen)
        {
            AppLog.Info($"update: card not opened ({from}): the {(_firstRunOpen ? "first-run" : "update")} card is open");
            return;
        }
        _updateCardOpen = true;
        _cardGeneration++;
        _cardPhase = UpdateCardModel.InitialPhase(offer);
        _updateCard.Show(UpdateCardModel.For(offer, _cardPhase));
        _ready?.Hide(); // the card takes the ready screen's place at the top-left
        // The state it opens on counts: a card opened on the ready screen, Paused or Finished closes when playback starts.
        _cardWatch.Opened();
        _cardWatch.ShouldClose(_screen.State, ready: _ready is not null);
        _screen.SetUpdateCardOpen(true); // the view shows it (unless the error card is up)
        AppLog.Info($"update: card opened ({from}, {_cardPhase.ToString().ToLowerInvariant()})");
    }

    /// <summary>
    /// Closes the card (<paramref name="why"/>: not now, skip, playback resumed, new item…) and cancels any download with it, for
    /// <paramref name="cancelReason"/> (else <paramref name="why"/>). The ready screen comes back if it exists, and the lines follow.
    /// </summary>
    void CloseUpdateCard(string why, string? cancelReason = null)
    {
        if (!_updateCardOpen) return;
        _updateCardOpen = false;
        _cardWatch.Closed();
        CancelDownload(cancelReason ?? why);
        _updateCard.Hide();
        if (!_closed) _screen.SetUpdateCardOpen(false);
        _ready?.Show();
        AppLog.Info($"update: card closed ({why})");
        RefreshOfferLines();
    }

    /// <summary>A card button (UI thread). Nothing is picked while the install is under way.</summary>
    void OnUpdateChoice(UpdateChoice choice)
    {
        if (_closed || !_updateCardOpen || _installing || Updates is not { } update || _offer is not { } offer) return;
        switch (choice)
        {
            case UpdateChoice.WhatsNew or UpdateChoice.ReleasePage:
                AppLog.Info("update: user chose release page");
                OpenReleasePage(offer.HtmlUrl);
                break;
            case UpdateChoice.Update or UpdateChoice.TryAgain or UpdateChoice.Install when offer.PageOnly:
                AppLog.Info("update: this copy offers the release page only, nothing downloads");
                break;
            case UpdateChoice.Install when offer.Ready is { } ready:
                InstallKept(update, offer, ready);
                break;
            case UpdateChoice.Update or UpdateChoice.TryAgain or UpdateChoice.Install:
                StartDownload(update, offer, choice == UpdateChoice.TryAgain ? "try again" : "update");
                break;
            case UpdateChoice.Cancel:
                CloseUpdateCard("cancel", cancelReason: "user");
                break;
            case UpdateChoice.Skip:
                SkipOffer(update, offer);
                break;
            case UpdateChoice.NotNow:
                AppLog.Info("update: user chose not now");
                _offerNotNow = true;
                CloseUpdateCard("not now");
                break;
        }
    }

    // ---- The download and the install (design "Download and verify", "Launch, and why Marquee has exited first") ----

    /// <summary>
    /// "Update and restart" or "Try again": the card shows the progress, and the download runs on a worker. A pick while a
    /// download runs (or the last one is still stopping) does nothing. Verified goes straight to the install; a failure shows
    /// its face; a cancel was logged, and the card closed, where it happened.
    /// </summary>
    async void StartDownload(UpdateServices update, UpdateOffer offer, string choice)
    {
        if (_download is { Done: false })
        {
            AppLog.Info($"update: {choice} ignored, a download is {(_download.CancelReason is null ? "running" : "still stopping")}");
            return;
        }
        AppLog.Info($"update: user chose {choice}");
        var run = new DownloadRun();
        _download = run;
        ShowCardPhase(offer, UpdateCardPhase.Downloading);
        var token = run.Cts.Token;
        var downloader = update.Downloader;
        DownloadResult result;
        try
        {
            result = await Task.Run(() => downloader.DownloadAsync(offer, p => _ui.TryEnqueue(() => OnDownloadProgress(run, p)), token));
        }
        catch (Exception ex) // the downloader never throws; the card must not stay on its progress if it did
        {
            AppLog.Warn($"update: download failed: {ex.GetType().Name}: {ex.Message}");
            result = new DownloadResult(DownloadOutcome.Failed, null, ex.GetType().Name);
        }
        run.Done = true;
        run.Cts.Dispose();
        OnDownloadDone(update, offer, run, result);
    }

    /// <summary>A whole-percent change (UI thread), drawn only while this download is the card's.</summary>
    void OnDownloadProgress(DownloadRun run, int percent)
    {
        if (_closed || run.Done || run.CancelReason is not null || !ReferenceEquals(_download, run)) return;
        run.Percent = percent;
        _updateCard.SetPercent(percent);
    }

    /// <summary>
    /// The download's end (UI thread). A verified installer is kept whatever became of the card (the offer reads "downloaded ·
    /// Install…" from then on); it is installed only while this download is still the open card's.
    /// </summary>
    void OnDownloadDone(UpdateServices update, UpdateOffer offer, DownloadRun run, DownloadResult result)
    {
        if (ReferenceEquals(_download, run)) _download = null;
        if (result is { Outcome: DownloadOutcome.Verified, Ready: { } kept } && _offer is { } current && current.Version == offer.Version)
            _offer = current with { Ready = kept };
        if (_closed) return;
        if (run.CancelReason is not null || !_updateCardOpen)
        {
            // Cancelled where it happened (logged there, the card closed with it).
            if (result.Outcome == DownloadOutcome.Verified) RefreshOfferLines();
            return;
        }
        var shown = _offer ?? offer;
        switch (result.Outcome)
        {
            case DownloadOutcome.Verified when result.Ready is { } ready:
                InstallAndRestart(update, ready);
                break;
            case DownloadOutcome.ChecksumMismatch:
                ShowCardPhase(shown, UpdateCardPhase.ChecksumFailed);
                break;
            case DownloadOutcome.Cancelled:
                // Not this window's cancel (it records its reason first): nothing to resume, so the card closes.
                AppLog.Info("update: download cancelled (unknown)");
                CloseUpdateCard("download cancelled");
                break;
            default: // Failed, or Busy (another download still running): Try again is the way on
                if (result.Outcome == DownloadOutcome.Busy) AppLog.Info("update: download not started, another one is running");
                ShowCardPhase(shown, UpdateCardPhase.DownloadFailed);
                break;
        }
    }

    /// <summary>
    /// Cancels the running download for <paramref name="reason"/>, logged here, once (the first reason wins): the card's result
    /// may never come back (the window closed), and the reason is known only here.
    /// </summary>
    void CancelDownload(string reason)
    {
        if (_download is not { Done: false, CancelReason: null } run) return;
        run.CancelReason = reason;
        AppLog.Info($"update: download cancelled ({reason})");
        run.Cts.Cancel();
    }

    /// <summary>
    /// "Install and restart" on a kept installer: it is hashed again on a worker first. A mismatch (or a missing file) offers a
    /// fresh download; a card closed meanwhile (playback resumed, a new item, the window) installs nothing.
    /// </summary>
    async void InstallKept(UpdateServices update, UpdateOffer offer, ReadyInstaller ready)
    {
        if (_download is { Done: false }) return;
        AppLog.Info("update: user chose install");
        _installing = true;
        int generation = _cardGeneration;
        var token = _updateCts.Token;
        var downloader = update.Downloader;
        bool usable;
        try
        {
            usable = await Task.Run(() => downloader.VerifyKeptAsync(ready, token));
        }
        catch (OperationCanceledException)
        {
            _installing = false;
            return; // the window closed
        }
        catch (Exception ex)
        {
            AppLog.Warn($"update: the kept installer could not be checked: {ex.GetType().Name}: {ex.Message}");
            usable = false;
        }
        _installing = false;
        if (_closed) return;
        bool sameCard = _updateCardOpen && generation == _cardGeneration;
        if (!usable)
        {
            // VerifyKeptAsync deleted it and cleared the record: the offer is a fresh download again.
            if (_offer is { } current && current.Version == offer.Version) _offer = current with { Ready = null };
            if (sameCard && _offer is { } fresh) ShowCardPhase(fresh, UpdateCardPhase.Offer);
            RefreshOfferLines();
            return;
        }
        if (!sameCard)
        {
            AppLog.Info("update: install not started, the card closed while the installer was checked");
            return;
        }
        InstallAndRestart(update, ready);
    }

    /// <summary>
    /// The hand-over to <c>Main</c> (UI thread), in one synchronous step with no await: the in-process flag, update mode for
    /// single instance (one-way), then the normal close, so the resume point is saved and HDR restored. No Closing handler can
    /// cancel it (the window has none). <c>Main</c> commits and starts the installer once the window has gone (Task 11).
    /// </summary>
    void InstallAndRestart(UpdateServices update, ReadyInstaller ready)
    {
        if (_closed || _installing) return;
        _installing = true;
        _download = null; // done: nothing for the teardown to cancel
        update.InstallRequested = ready;
        SingleInstance.PrepareUpdate();
        Close();
    }

    /// <summary>The open card's face for <paramref name="phase"/> (a download starts at 0 %).</summary>
    void ShowCardPhase(UpdateOffer offer, UpdateCardPhase phase)
    {
        _cardPhase = phase;
        _updateCard.Show(UpdateCardModel.For(offer, phase));
    }

    /// <summary>
    /// Skip this version: saved (<c>skippedVersion</c>), and every surface for it goes. A verified installer kept for it is
    /// deleted on a worker and its record cleared.
    /// </summary>
    void SkipOffer(UpdateServices update, UpdateOffer offer)
    {
        var version = offer.Version.ToString();
        AppLog.Info($"update: user chose skip {version}");
        if (!update.Store.Change(s => s with { SkippedVersion = version }))
            AppLog.Warn($"update: skip {version} was not saved (it is offered again next launch)");
        _offer = null;
        _ = Task.Run(() => DropKeptInstaller(update, version));
        CloseUpdateCard("skip");
    }

    /// <summary>On a worker: the kept installer for a skipped version, if there is one, is deleted and its record cleared.</summary>
    static void DropKeptInstaller(UpdateServices update, string version)
    {
        try
        {
            if (update.Store.Load().Ready is not { } kept || kept.Version != version) return;
            var path = Path.Combine(update.UpdatesDir, kept.File);
            bool deleted = true;
            try { File.Delete(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { deleted = false; }
            update.Store.Change(s => s.Ready is { } r && r.Version == version ? s with { Ready = null } : s);
            AppLog.Info(deleted
                ? $"update: the kept installer for {version} was deleted (skipped)"
                : $"update: the kept installer for {version} is in use, left for the sweep (skipped)");
        }
        catch (Exception ex)
        {
            AppLog.Warn($"update: removing the kept installer for {version} failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>The release page in the default browser (never under a dev script, which only logs it).</summary>
    async void OpenReleasePage(string url)
    {
#if DEBUG
        if (DevScriptSet)
        {
            AppLog.Info($"update: dev: would open {url}");
            return;
        }
#endif
        try
        {
            if (!await Windows.System.Launcher.LaunchUriAsync(new Uri(url))) AppLog.Warn("update: the release page did not open");
        }
        catch (Exception ex)
        {
            AppLog.Warn($"update: the release page did not open: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>The teardown's step: the check and any download stop with the window.</summary>
    void CancelUpdateWork()
    {
        CancelDownload("window closed");
        _updateCts.Cancel();
    }
}
