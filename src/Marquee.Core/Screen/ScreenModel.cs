using Marquee.Core.Playback;

namespace Marquee.Core.Screen;

public enum Card { None, Paused, Finished, Error }

/// <param name="Retrying">
/// A Retry is reopening the media: the error card stays with <see cref="ScreenModel.ReconnectingLine"/> as its line and its
/// Retry disabled (Close stays live), until the new media attaches or fails.
/// </param>
/// <param name="SetupCard">
/// The first-run card shows (M5). Precedence: Error &gt; the first-run card &gt; Finished and Paused. It is open and no error
/// card shows: the error card hides it (and its dim) until the error clears. While it shows, the view draws it instead of
/// the Finished or Paused card and the notice; the buffering line still shows, placed below it. <see cref="Card"/> is
/// unchanged by it: the keys still act on the card under it.
/// </param>
/// <param name="UpdateCard">
/// The update card shows (M10). Precedence as <paramref name="SetupCard"/>: Error &gt; the update card &gt; Finished and Paused.
/// The app never opens it together with the first-run card. <see cref="Card"/> is unchanged by it.
/// </param>
/// <param name="OpeningLine">
/// The opening line (after M6 acceptance): <see cref="ScreenModel.OpeningText"/> once an open has waited
/// <see cref="ScreenModel.OpeningLineDelay"/> without the item opening, <see cref="ScreenModel.WaitingForStreamText"/> once the
/// source reported a stall during that open, else null. Drawn in the buffering line's place and look, never with it: null
/// while <see cref="BufferingLine"/> shows, while any card shows (Error &gt; Finished &gt; Paused outrank it as they do the
/// buffering line), and on the ready screen.
/// </param>
public sealed record ScreenState(
    Card Card, bool Dim, bool BarVisible, bool CursorVisible, bool BufferingLine, string? Notice, string? ErrorMessage,
    bool Retrying = false, bool SetupCard = false, string? OpeningLine = null, bool UpdateCard = false)
{
    /// <summary>The text in the buffering line's place: "Buffering…", an opening text, or null when the place is empty.</summary>
    public string? WaitLine => BufferingLine ? ScreenModel.BufferingText : OpeningLine;
}

public enum TapResult { None, TogglePlay, ClosePanel }

public sealed record DoubleTapResult(bool ToggleFullscreen, bool UndoPlayToggle);

/// <summary>
/// What the playback screen shows, derived from a handful of inputs: the card (Error &gt; Finished &gt; Paused &gt; None), the
/// dim, the bottom bar, the cursor, the buffering line, the opening line in its place (an open waiting 1 s: "Opening…", or
/// "Waiting for the stream…" after a stall; see <see cref="OpenStarted"/>) and a short-lived notice. Pure logic with no UI types.
/// <para>
/// Thread-safe like <see cref="Playback.PlaybackStatus"/>: one lock, timers from the injected clock, and a per-timer epoch so
/// a stale callback does nothing. <see cref="Changed"/> is raised on the calling thread (or the timer's), outside the lock,
/// only when <see cref="State"/> actually changed; handlers must be quick and marshal to the UI themselves.
/// </para>
/// </summary>
public sealed class ScreenModel(TimeProvider clock) : IDisposable
{
    public static readonly TimeSpan IdleHide = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan NoticeLife = TimeSpan.FromSeconds(1.5);
    public static readonly TimeSpan PlayerErrorDelay = TimeSpan.FromSeconds(1);

    /// <summary>The error card's line while a Retry reopens the media (never the buffering line: that is for real starvation).</summary>
    public const string ReconnectingLine = "Reconnecting…";

    /// <summary>The buffering line's text: playback is starved (the 1 s rule is in <see cref="PlaybackStatus"/>).</summary>
    public const string BufferingText = "Buffering…";

    /// <summary>The opening line: an open has waited <see cref="OpeningLineDelay"/> without the item opening.</summary>
    public const string OpeningText = "Opening…";

    /// <summary>The opening line once the source has reported a stall during the open.</summary>
    public const string WaitingForStreamText = "Waiting for the stream…";

    /// <summary>How long an open waits before the opening line shows (the buffering line's 1 s).</summary>
    public static readonly TimeSpan OpeningLineDelay = TimeSpan.FromSeconds(1);

    private readonly object _gate = new();
    private bool _started, _userPaused, _buffering, _ended;
    private PlayIntent _intent; // paused: the player reports Paused and no Play is pending
    private bool _pointerActive, _overBar, _panelOpen, _disposed, _lastTapToggled, _retrying, _ready, _setupCard, _updateCard, _noticeCalmOnly, _dark;
    // The opening phase: an open is under way (until the item opens, or an error card ends it); its second has passed; the
    // source reported a stall during it.
    private bool _opening, _openingDue, _openStalled;
    private string? _notice, _error, _pendingPlayerError;
    private ITimer? _idleTimer, _noticeTimer, _errorTimer, _openingTimer;
    private int _idleEpoch, _noticeEpoch, _errorEpoch, _openingEpoch;

    public ScreenState State { get { lock (_gate) return Compute(); } }

    /// <summary>
    /// The play intent's paused state (<see cref="PlayIntent.Paused"/>): the player reports Paused and no Play is pending. Unlike
    /// <see cref="Card.Paused"/> it ignores the opening rule, the cards and errors: whether a Play asked for is still on its way.
    /// </summary>
    public bool PlayIntentPaused { get { lock (_gate) return _intent.Paused; } }

    public event Action? Changed;

    /// <summary>
    /// The player reports Paused (true) or any other state (false). Opening passes through Paused before the first Playing:
    /// until <see cref="OnPlaying"/> or <see cref="UserPaused"/>, that is not shown as a pause. Nor is it while a Play is
    /// pending (<see cref="PlayIntent"/>): the player holds a Play behind a start waiting on the network.
    /// </summary>
    public void SetPaused(bool paused) => Update(() => _intent.OnPlayerPaused(paused));

    public void SetBufferingLine(bool show) => Update(() => _buffering = show);

    /// <summary>The media ended: the Finished card, and a pending Play goes with the item.</summary>
    public void OnEnded() => Update(() =>
    {
        _ended = true;
        _intent.Clear();
    });

    /// <summary>
    /// Playback is Playing: the opening is over (a Paused from now on is a pause), Watch again's card clears, and a pending
    /// Play is done.
    /// </summary>
    public void OnPlaying() => Update(() =>
    {
        _ended = false;
        _started = true;
        _userPaused = false; // the opening is over: _started alone says a Paused is a pause now
        _intent.OnPlaying();
    });

    /// <summary>
    /// The user asked for a pause (the toggle's Pause, or Windows' media keys). Before the first Playing it makes the
    /// Paused state count, so a pause during a slow opening shows the paused card instead of a screen that looks frozen. A
    /// pending Play is dropped. Call it before pausing the player.
    /// </summary>
    public void UserPaused() => Update(ApplyUserPause);

    /// <summary>
    /// Play was asked of the player: the app's own start (the first open, a Retry's or a resumed open's start, Watch
    /// again), Windows' media keys, or the toggle's Play. Until the player reports Playing, its Paused is no pause: Media
    /// Foundation holds the Play while a start waits on the network, and the screen shows the wait (the buffering line),
    /// not a paused card. Call it before playing.
    /// </summary>
    public void PlayRequested() => Update(() => _intent.PlayRequested());

    /// <summary>
    /// Space or a click: Pause when the player runs (<paramref name="playerRunning"/>: Playing, Buffering or Opening) or a
    /// Play is pending, so a second press while the player still holds the first Play pauses again; else Play. The choice
    /// is recorded as <see cref="UserPaused"/> or <see cref="PlayRequested"/> record it, in the same step; the caller then
    /// pauses or plays the player. <see cref="PlayToggle.None"/> once disposed.
    /// </summary>
    public PlayToggle TogglePlay(bool playerRunning)
    {
        var toggle = PlayToggle.None;
        Update(() =>
        {
            toggle = _intent.Next(playerRunning);
            if (toggle == PlayToggle.Pause) ApplyUserPause();
            else _intent.PlayRequested();
        });
        return toggle;
    }

    private void ApplyUserPause()
    {
        _userPaused = true;
        _intent.PauseRequested();
    }

    /// <summary>
    /// The source failed for good: shown at once, and replaces a pending player error. It also ends a Retry's reconnecting
    /// state: the new error shows with Retry enabled.
    /// </summary>
    public void OnSourceError(string message) => Update(() =>
    {
        CancelError();
        _error = message;
        _retrying = false;
        EndOpening();
    });

    /// <summary>
    /// Media Foundation reported a failure. Shown after <see cref="PlayerErrorDelay"/> so a source error, which usually
    /// follows within moments with a better message, replaces it. Ignored while an error is already showing or pending.
    /// </summary>
    public void OnPlayerError(string message) => Update(() =>
    {
        if (_error is not null || _pendingPlayerError is not null) return;
        _pendingPlayerError = message;
        int epoch = ++_errorEpoch;
        _errorTimer = clock.CreateTimer(_ => OnPlayerErrorDelayElapsed(epoch), null, PlayerErrorDelay, Timeout.InfiniteTimeSpan);
    });

    /// <summary>Drops the shown error and any pending player error.</summary>
    public void ClearError() => Update(() =>
    {
        CancelError();
        _error = null;
    });

    /// <summary>
    /// A Retry is reopening the media (true): the shown error and any pending player error go, and the error card stays with
    /// <see cref="ReconnectingLine"/> and its Retry disabled, however long the open takes (no timer). False when the new media
    /// has attached: the card goes, unless an error came first. It never touches an error: one that arrived (it ends the
    /// reconnecting state itself) stays.
    /// <para>
    /// While the card shows, its line is the wait's: the opening line never shows under it. When the card goes (false) while
    /// the item has still to open, the opening line's second starts again, so no line flashes between the card and the
    /// opened item; a slow open after it shows its line then. A stall seen during the reopen is still this open's: the line
    /// reads "Waiting for the stream…".
    /// </para>
    /// </summary>
    public void Retrying(bool retrying) => Update(() =>
    {
        if (retrying)
        {
            CancelError();
            _error = null;
        }
        else if (_retrying && _opening) RestartOpeningDelay();
        _retrying = retrying;
    });

    /// <summary>
    /// An open starts (the first launch, a Retry's reopen, a replacement): the opening phase starts afresh. After
    /// <see cref="OpeningLineDelay"/> without <see cref="Opened"/>, the opening line shows (<see cref="ScreenState.OpeningLine"/>).
    /// </summary>
    public void OpenStarted() => Update(() =>
    {
        _opening = true;
        RestartOpening();
    });

    /// <summary>
    /// The source reported a stall (a retry) during the open: the opening line reads <see cref="WaitingForStreamText"/>, at
    /// once if its second has passed, else when it does. Nothing while no open is under way: a stall while the item plays is
    /// the buffering rule's, and network retries alone never show a line.
    /// </summary>
    public void OpenStalled() => Update(() =>
    {
        if (_opening) _openStalled = true;
    });

    /// <summary>The item opened (Media Foundation's MediaOpened for the current item): the opening phase and its line end.</summary>
    public void Opened() => Update(EndOpening);

    /// <summary>
    /// A new item is opening on the player (Retry): its opening passes through Paused before the first Playing again, which
    /// is no pause, so the opening rule starts afresh (as for the first item). The Finished state and a pending Play (the
    /// old item's) go too.
    /// </summary>
    public void Reopening() => Update(() =>
    {
        _started = false;
        _userPaused = false;
        _ended = false;
        _intent.Clear();
    });

    public void PointerMoved() => Update(() =>
    {
        _pointerActive = true;
        Restart(ref _idleTimer, ref _idleEpoch, IdleHide, OnIdleElapsed);
    });

    public void SetPointerOverBar(bool over) => Update(() => _overBar = over);

    public void SetPanelOpen(bool open) => Update(() => _panelOpen = open);

    /// <summary>
    /// The ready screen (launched with no source, M5): nothing plays, so the bar never shows and the cursor never hides.
    /// False once a source opens.
    /// </summary>
    public void SetReady(bool ready) => Update(() => _ready = ready);

    /// <summary>
    /// The first-run card is open (true) or closed: it shows unless the error card does (<see cref="ScreenState.SetupCard"/>),
    /// and the cursor stays while it is open, for its buttons.
    /// </summary>
    public void SetSetupCardOpen(bool open) => Update(() => _setupCard = open);

    /// <summary>
    /// The update card is open (true) or closed (M10): it shows unless the error card does (<see cref="ScreenState.UpdateCard"/>),
    /// and the cursor stays while it is open, for its buttons.
    /// </summary>
    public void SetUpdateCardOpen(bool open) => Update(() => _updateCard = open);

    /// <summary>
    /// OLED care has the screen black (true): no cursor shows, wherever it would (a static cursor would burn in). Nothing else
    /// changes. False when it wakes.
    /// </summary>
    public void SetDark(bool dark) => Update(() => _dark = dark);

    public void ShowNotice(string text) => ShowNotice(text, NoticeLife);

    public void ShowNotice(string text, TimeSpan life) => Update(() =>
    {
        _notice = text;
        _noticeCalmOnly = false;
        Restart(ref _noticeTimer, ref _noticeEpoch, life, OnNoticeElapsed);
    });

    /// <summary>
    /// A notice that only a calm screen holds (M10): it is dropped at the first state change where nothing calm holds it, that is
    /// where there is no ready screen and the card is <see cref="Card.None"/> (playback runs), as well as at the end of
    /// <paramref name="life"/>. Called with no calm screen, it is dropped at once.
    /// </summary>
    public void ShowCalmNotice(string text, TimeSpan life) => Update(() =>
    {
        _notice = text;
        _noticeCalmOnly = true;
        Restart(ref _noticeTimer, ref _noticeEpoch, life, OnNoticeElapsed);
    });

    /// <summary>A single click. A double-click may still undo a toggle (see <see cref="DoubleTap"/>).</summary>
    public TapResult Tap()
    {
        lock (_gate)
        {
            if (_disposed) return TapResult.None;
            TapResult result;
            if (_panelOpen) result = TapResult.ClosePanel;
            else if (Compute().Card is Card.Finished or Card.Error) result = TapResult.None;
            else result = TapResult.TogglePlay;
            _lastTapToggled = result == TapResult.TogglePlay;
            return result;
        }
    }

    /// <summary>A double click: always toggles fullscreen, and undoes the play toggle its first click made, once.</summary>
    public DoubleTapResult DoubleTap()
    {
        lock (_gate)
        {
            if (_disposed) return new DoubleTapResult(false, false);
            bool undo = _lastTapToggled;
            _lastTapToggled = false;
            return new DoubleTapResult(true, undo);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _idleEpoch++;
            _noticeEpoch++;
            _errorEpoch++;
            _openingEpoch++;
            _idleTimer?.Dispose();
            _noticeTimer?.Dispose();
            _errorTimer?.Dispose();
            _openingTimer?.Dispose();
            _idleTimer = _noticeTimer = _errorTimer = _openingTimer = null;
        }
    }

    private ScreenState Compute()
    {
        // Opening passes through Paused before the first Playing: that is a pause only when the user asked for one. A
        // Paused while a Play is pending is the player holding that Play (PlayIntent), no pause either.
        bool paused = _intent.Paused && (_started || _userPaused);
        Card card = _error is not null || _retrying ? Card.Error
            : _ended ? Card.Finished
            : paused ? Card.Paused
            : Card.None;
        bool bar = !_ready && (_pointerActive || paused || _overBar || _panelOpen) && card is not (Card.Finished or Card.Error);
        // The cursor shows wherever there is something to click: the cards' buttons, the open panel, the bar under the pointer,
        // the ready screen and the first-run card.
        bool cursor = !_dark && (_pointerActive || card != Card.None || _panelOpen || _overBar || _ready || _setupCard || _updateCard);
        bool buffering = _buffering && card == Card.None;
        // The opening line: in the buffering line's place, never with it, and under any card (as the buffering line is).
        string? opening = _opening && _openingDue && !buffering && card == Card.None && !_ready
            ? _openStalled ? WaitingForStreamText : OpeningText
            : null;
        return new ScreenState(card, card != Card.None, bar, cursor, buffering, _notice,
            _retrying ? ReconnectingLine : _error, _retrying, SetupCard: _setupCard && card != Card.Error, OpeningLine: opening,
            UpdateCard: _updateCard && card != Card.Error);
    }

    private void Update(Action apply)
    {
        bool changed;
        lock (_gate)
        {
            if (_disposed) return;
            var before = Compute();
            apply();
            DropCalmNotice();
            changed = before != Compute();
        }
        if (changed) Changed?.Invoke();
    }

    /// <summary>A calm-only notice goes when nothing calm holds it: no ready screen, and no card.</summary>
    private void DropCalmNotice()
    {
        if (!_noticeCalmOnly || _notice is null || _ready) return;
        if (Compute().Card != Card.None) return;
        _notice = null;
        _noticeCalmOnly = false;
    }

    private void Restart(ref ITimer? timer, ref int epoch, TimeSpan due, Action<int> onElapsed)
    {
        timer?.Dispose();
        int mine = ++epoch;
        timer = clock.CreateTimer(_ => onElapsed(mine), null, due, Timeout.InfiniteTimeSpan);
    }

    /// <summary>An open's start: its second starts, with no stall seen yet.</summary>
    private void RestartOpening()
    {
        _openStalled = false;
        RestartOpeningDelay();
    }

    /// <summary>The opening's second starts again (an open's start, or the Retry card leaving); a stall seen stays.</summary>
    private void RestartOpeningDelay()
    {
        _openingDue = false;
        Restart(ref _openingTimer, ref _openingEpoch, OpeningLineDelay, OnOpeningElapsed);
    }

    /// <summary>The opening phase is over (the item opened, or an error card ended it): its timer, if any, does nothing.</summary>
    private void EndOpening()
    {
        _opening = _openingDue = _openStalled = false;
        _openingEpoch++;
        _openingTimer?.Dispose();
        _openingTimer = null;
    }

    private void CancelError()
    {
        _errorEpoch++;
        _errorTimer?.Dispose();
        _errorTimer = null;
        _pendingPlayerError = null;
    }

    private void OnIdleElapsed(int epoch) => Fire(() => epoch == _idleEpoch, () => _pointerActive = false);

    private void OnNoticeElapsed(int epoch) => Fire(() => epoch == _noticeEpoch, () => _notice = null);

    private void OnOpeningElapsed(int epoch) => Fire(() => epoch == _openingEpoch && _opening, () => _openingDue = true);

    private void OnPlayerErrorDelayElapsed(int epoch) =>
        Fire(() => epoch == _errorEpoch && _pendingPlayerError is not null, () =>
        {
            _error = _pendingPlayerError;
            _pendingPlayerError = null;
            _retrying = false;
            EndOpening();
        });

    private void Fire(Func<bool> current, Action apply)
    {
        bool changed;
        lock (_gate)
        {
            if (_disposed || !current()) return;
            var before = Compute();
            apply();
            changed = before != Compute();
        }
        if (changed) Changed?.Invoke();
    }
}
