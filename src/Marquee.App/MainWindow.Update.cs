using Marquee.Core.Screen;
using Marquee.Core.Update;

namespace Marquee.App;

/// <summary>
/// The update check's surfaces (design M10 "The surfaces", "Consent and disclosure"): the check at calm moments (the ready
/// screen, an item's first Playing, the Finished card), the one-time disclosure notice, the quiet offer lines on the ready
/// screen and the Finished card, the menu's "Update to Marquee X…" item and the update card. Nothing shows over a playing film:
/// an offer found during playback waits in <see cref="_offer"/>. The download and the install are the card's next steps.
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
    // The window's lifetime for update work (cancelled at close), and the one download's (the card's next step).
    readonly CancellationTokenSource _updateCts = new();
    CancellationTokenSource? _downloadCts = null; // set by the card's download (none yet)
    // The startup work every check waits for (the verdict and the sweep, the card's next step), so a check never races it.
    Task _updateStartup = Task.CompletedTask;
    bool _updateCardOpen;
    // The disclosure was shown (seeded from the store at startup, then set in memory: never a disk read on the UI thread).
    bool _noticeShown;
    // A notice queued for the next calm moment ("Updated to Marquee X"), shown through the disclosure's gate.
    string? _updatedNotice;
    // Closes the open card when playback starts (edge-triggered: only states seen after it opened count).
    readonly UpdateCardWatch _cardWatch = new();
    // The offer last logged as shown on each surface (once per offer per surface).
    ReleaseVersion? _offerLoggedReady, _offerLoggedFinished;

    /// <summary>The update services for this window, or null: the build never checks, or the launch is a check mode.</summary>
    UpdateServices? Updates => _launch is { IsCheckMode: true } ? null : _services.Update;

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
    /// notice on screen makes it wait for the next such moment. Never while an item plays, never in a check mode.
    /// </summary>
    void TryShowCalmNotices()
    {
        if (_closed || Updates is null || (_noticeShown && _updatedNotice is null)) return;
        if (UpdateSurfaces.CalmSpot(_screen.State, ready: _ready is not null) is not { } spot) return;
        if (_updatedNotice is { } updated)
        {
            _updatedNotice = null;
            _screen.ShowCalmNotice(updated, UpdateText.UpdatedLife);
            AppLog.Info($"update: notice \"{updated}\" shown ({Describe(spot)})");
            return; // the disclosure, if due, takes the next calm moment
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
    /// Closes the card (<paramref name="why"/>: not now, skip, playback resumed, new item…) and cancels any download with it.
    /// The ready screen comes back if it exists, and the lines follow.
    /// </summary>
    void CloseUpdateCard(string why)
    {
        if (!_updateCardOpen) return;
        _updateCardOpen = false;
        _cardWatch.Closed();
        _downloadCts?.Cancel();
        _updateCard.Hide();
        if (!_closed) _screen.SetUpdateCardOpen(false);
        _ready?.Show();
        AppLog.Info($"update: card closed ({why})");
        RefreshOfferLines();
    }

    /// <summary>A card button (UI thread). The download and the install are the card's next steps.</summary>
    void OnUpdateChoice(UpdateChoice choice)
    {
        if (_closed || !_updateCardOpen || Updates is not { } update || _offer is not { } offer) return;
        switch (choice)
        {
            case UpdateChoice.WhatsNew or UpdateChoice.ReleasePage:
                AppLog.Info("update: user chose release page");
                OpenReleasePage(offer.HtmlUrl);
                break;
            case UpdateChoice.Skip:
                SkipOffer(update, offer);
                break;
            case UpdateChoice.NotNow:
                AppLog.Info("update: user chose not now");
                _offerNotNow = true;
                CloseUpdateCard("not now");
                break;
            default:
                AppLog.Info($"update: {choice.ToString().ToLowerInvariant()} is not available yet");
                break;
        }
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
        _updateCts.Cancel();
        _downloadCts?.Cancel();
    }
}
