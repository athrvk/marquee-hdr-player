using Marquee.Core.Identity;
using Marquee.Core.Screen;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;

namespace Marquee.App;

/// <summary>
/// Applies the <see cref="ScreenModel"/>'s <see cref="ScreenState"/> to the views (design "The screen"): the intermission card
/// and its dim, the buffering line (or the opening line, in its place and look), the subtitle line's lift, the notice line,
/// the bottom bar and its times (whole before an item opens: 0:00, no fill, "--:--"), and the cursor.
/// It also feeds the model the pointer moves and the pointer over the bar. The views are created here in their z-order: the
/// dim directly above the picture (on the root), then, in the overlay layer, the buffering line, the subtitle line and the
/// picture subtitles (z 0, in that order), the notice line (10), the bar (20), the card (30) and the first-run card (50, M5,
/// with its own dim on the root) and the update card (50, M10, its dim on the root too); the panel (100) is added after. The pointer-move filter and the cursor stay on the root.
/// <para>
/// The first-run card shows when the model says so (<see cref="ScreenState.SetupCard"/>: open, and no error card). While it
/// shows, the Finished or Paused card is not drawn (it shares its corner), and the buffering line and the notice line move
/// below it, so real starvation and a notice (the resume line, say) are still seen. M10: the update card
/// (<see cref="ScreenState.UpdateCard"/>) takes the same corner, precedence and placement rules, with its own dim; the app
/// never opens both.
/// </para>
/// <para>
/// <see cref="ScreenModel.Changed"/> arrives on any thread: a render is always queued to the UI thread and reads the state
/// there, so a render never runs inside another (hiding the bar raises <see cref="BottomBar.PointerOverChanged"/>, which
/// changes the model again). The card is rebuilt only when its kind or content changes, never on the 250 ms time tick, so
/// a click on it is never lost to a rebuild.
/// </para>
/// <para>
/// Not live (<c>--overlay-check</c>): only the subtitle overlays are made (the line for the check's own phases; the picture
/// overlay is never wired there). The model is still fed and <see cref="ErrorShown"/> still raised, but nothing else is
/// drawn and the cursor is left alone, so the DV check sees exactly one overlay kind at a time. UI thread only, apart from the model's events.
/// </para>
/// <para>
/// M7: while the stats panel shows at the top-right, the window passes its left edge less the gap
/// (<see cref="KeepTextLeftOf"/>): the card, the first-run card, the notice line and the buffering line keep left of it.
/// </para>
/// </summary>
sealed class ScreenView
{
    static readonly TimeSpan TimesInterval = TimeSpan.FromMilliseconds(250);
    // The media flyout's timeline (M6) rides the same tick: one TimelineTick every 20 ticks (5 s).
    const int TimelineTicks = 20;

    readonly ScreenModel _model;
    readonly CursorGrid _root;
    readonly DispatcherQueue _queue;
    readonly bool _live;
    readonly Func<bool> _canRetry;
    readonly Func<(TimeSpan Position, TimeSpan Duration)?> _times;
    readonly Func<IReadOnlyList<Chip>> _chips;
    readonly Func<TitleInfo?> _title;
    readonly Func<string?> _upNext;
    readonly Func<TimeSpan, string?>? _chapterTitleAt;
    readonly Func<(string Text, string Link)?>? _updateLine;
    readonly IntermissionCard? _card;
    readonly Thickness _bufferingMargin;
    bool _bufferingBelowSetup;
    /// <summary>The x the top-left views keep left of while the stats panel shows, else null (<see cref="KeepTextLeftOf"/>).</summary>
    double? _textRight;
    readonly FrameworkElement? _bufferingLine;
    readonly NoticeLine? _notice;
    readonly BottomBar? _bar;
    readonly DispatcherQueueTimer _tick;
    int _ticks;
    bool _barShown;
    int _renderQueued;
    bool _closed;
    bool _showTotal;
    ScreenState? _last;
    // What the card shows now: rebuilt only when one of these changes.
    Card _cardKind = Card.None;
    IReadOnlyList<Chip> _cardChips = [];
    TitleInfo? _cardTitle;
    string? _cardUpNext;
    (string Text, string Link)? _cardUpdate;
    string? _cardError;
    bool _cardRetrying, _cardCanRetry;
    (string? Text, NoticeSpot Spot) _shownNotice;
    Windows.Foundation.Point? _lastPointer;

    /// <param name="times">The position to show (a pending seek's target) and the duration, or null before the media opens.</param>
    /// <param name="chips">The paused card's chips for the current selection.</param>
    /// <param name="title">What's playing (the paused card's title block, the Finished line), or null while unknown. When it
    /// changes, the window calls <see cref="Refresh"/>: a card showing then is redrawn with it.</param>
    /// <param name="upNext">The Finished card's "Up next" line (M6), or null when no next episode is offered; read each time
    /// the card is drawn (UI thread). When it changes, the window calls <see cref="Refresh"/>.</param>
    /// <param name="canRetry">Read each time the error card is drawn (UI thread): false while there is nothing to reopen (no
    /// media was given, and none was handed over since), so the error card has no Retry.</param>
    /// <param name="chapterTitleAt">M9: the title of the chapter at a time on the bar, or null (no chapters shown, before the
    /// first): the hover label's line above the time (pre-flight F5). Null: no title line.</param>
    /// <param name="updateLine">M10: the Finished card's update line (the text and the link), or null when no offer line
    /// shows; read each time the Finished card is drawn (UI thread). When it changes, the window calls <see cref="Refresh"/>.
    /// A trailing optional argument, passed by name (pre-flight U19).</param>
    /// <param name="root">The window's root: the dims go on it (right after the video), and it takes the pointer-move filter
    /// and the cursor.</param>
    /// <param name="layer">The overlay layer (the root's child above the video and the dims): every view goes in it.</param>
    public ScreenView(CursorGrid root, Microsoft.UI.Xaml.Controls.Grid layer, ScreenModel model, DispatcherQueue queue, bool live,
        Func<(TimeSpan Position, TimeSpan Duration)?> times, Func<IReadOnlyList<Chip>> chips, Func<TitleInfo?> title,
        Func<string?> upNext, Func<bool> canRetry, Func<TimeSpan, string?>? chapterTitleAt = null,
        Func<(string Text, string Link)?>? updateLine = null)
    {
        _chapterTitleAt = chapterTitleAt;
        _updateLine = updateLine;
        _root = root;
        _model = model;
        _queue = queue;
        _live = live;
        _canRetry = canRetry;
        _times = times;
        _chips = chips;
        _title = title;
        _upNext = upNext;
        if (live)
        {
            _card = new IntermissionCard(root, layer); // its dim goes on the root, directly above the picture
            // The notice under the paused card follows the card's laid-out height (a title block makes it taller).
            _card.SizeChanged += () => _notice?.MoveTo(NoticeTop());
            _bufferingLine = StatusOverlay.BuildBufferingLine();
            _bufferingMargin = _bufferingLine.Margin;
            _bufferingLine.Visibility = Visibility.Collapsed;
            layer.Children.Add(_bufferingLine);
        }
        Subtitles = new SubtitleOverlay(layer, queue); // above the buffering line (same z-index, added later)
        Pictures = new PictureOverlay(layer); // the picture subtitles: the subtitle line's layer, never both showing
        // Made in every mode, so the window can wire it; drawn only when live (never shown in a check mode).
        FirstRun = new FirstRunCard(root, layer);
        FirstRun.SizeChanged += OnSetupCardSizeChanged;
        // M10: the update card, made as the first-run card is (its dim on the root right above the picture, its panel in the
        // overlay layer, in the same corner).
        Update = new UpdateCard(root, layer);
        Update.SizeChanged += OnSetupCardSizeChanged;
        if (live)
        {
            _notice = new NoticeLine(layer);
            _bar = new BottomBar(layer);
            _bar.PointerOverChanged += over => _model.SetPointerOverBar(over);
            _bar.PanelButtonClicked += () => PanelButtonClicked?.Invoke();
            _bar.RightTimeClicked += OnRightTimeClicked;
            _bar.FullscreenButtonClicked += () => FullscreenButtonClicked?.Invoke();
            _bar.ScrubHover += OnScrubHover;
            _bar.ScrubCommit += OnScrubCommit;
            _bar.DragChanged += dragging => ScrubbingChanged?.Invoke(dragging);
            _card!.ChipClicked += chip => ChipClicked?.Invoke(chip);
            _card.WatchAgainClicked += () => WatchAgainClicked?.Invoke();
            _card.PlayNextClicked += () => PlayNextClicked?.Invoke();
            _card.RetryClicked += () => RetryClicked?.Invoke();
            _card.CloseClicked += () => CloseClicked?.Invoke();
            _card.UpdateClicked += () => UpdateClicked?.Invoke();
        }

        _tick = queue.CreateTimer();
        _tick.Interval = TimesInterval;
        _tick.IsRepeating = true;
        _tick.Tick += (_, _) => OnTick();
        // Live, the tick runs for the window's life (M6): the bar's times while it shows, the flyout's timeline always.
        if (live) _tick.Start();

        root.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(OnPointerMoved), handledEventsToo: true);
        model.Changed += QueueRender;
    }

    /// <summary>The first-run card (made here for its z-order; the window fills it and wires its actions, the model shows it).</summary>
    public FirstRunCard FirstRun { get; }

    /// <summary>The update card (M10; made here as <see cref="FirstRun"/> is: the window fills it, the model shows it).</summary>
    public UpdateCard Update { get; }

    /// <summary>A card in the first-run card's corner changed height: the lines below it follow.</summary>
    void OnSetupCardSizeChanged()
    {
        if (_bufferingBelowSetup) PlaceBufferingLine(belowSetup: true);
        _notice?.MoveTo(NoticeTop()); // a notice under the card follows its laid-out height
    }

    /// <summary>
    /// The bottom of the card open in the first-run card's corner: the update card while it shows (M10), else the first-run
    /// card. The two never show together.
    /// </summary>
    double SetupCornerBottom => Update.IsShown ? Update.Bottom : FirstRun.Bottom;

    /// <summary>The subtitle line (made here for its z-order; the window wires it to the cue router or the overlay check).</summary>
    public SubtitleOverlay Subtitles { get; }

    /// <summary>
    /// The picture subtitles (made here, right after the subtitle line, for its z-order; the window wires it to the cue router,
    /// never in the overlay check).
    /// </summary>
    public PictureOverlay Pictures { get; }

    /// <summary>The bar as last drawn (live only; false before the first render and when not live). UI thread.</summary>
    public bool BarShown => _barShown;

    /// <summary>
    /// The bar was just shown or hidden (<see cref="BarShown"/> changed; live only, UI thread): the window re-places the
    /// picture subtitles above it or back down, as the subtitle line's lift follows it. Nothing else moves them here.
    /// </summary>
    public event Action? BarShownChanged;

    /// <summary>
    /// Every tick of the bar's times (250 ms, live only; UI thread), shown or not: the window's chapter hint reads the playback
    /// position here (M9), so it clears soon after the position passes the chapter's start.
    /// </summary>
    public event Action? Tick;

#if DEBUG
    /// <summary>
    /// Debug builds only: every tick of the bar's times (250 ms, live only; UI thread), shown or not, for the window's
    /// <c>MARQUEE_DEV_PICTURES</c> script.
    /// </summary>
    public event Action? DevTick;
#endif

    public event Action? PanelButtonClicked;
    public event Action? FullscreenButtonClicked;

    /// <summary>
    /// Keeps the top-left views (the card, the first-run card, the notice line, the buffering line) left of
    /// <paramref name="right"/>, a window x (the stats panel's left edge less the gap), or lifts the limit for null: each is
    /// then exactly as before. UI thread.
    /// </summary>
    public void KeepTextLeftOf(double? right)
    {
        _textRight = right;
        _card?.KeepLeftOf(right);
        FirstRun.KeepLeftOf(right);
        Update.KeepLeftOf(right);
        _notice?.KeepLeftOf(right);
        LimitBufferingLine();
    }

    /// <summary>
    /// The buffering line's text at its widest, from the line's own left (it moves under the first-run card): see
    /// <see cref="KeepTextLeftOf"/>. Only the text: the progress bar under it keeps its 220 px.
    /// </summary>
    void LimitBufferingLine()
    {
        if (_bufferingLine is not Microsoft.UI.Xaml.Controls.Panel { Children: [Microsoft.UI.Xaml.Controls.TextBlock text, ..] }) return;
        text.HorizontalAlignment = HorizontalAlignment.Left; // held, it never centres over the wider bar
        text.MaxWidth = _textRight is { } r ? Math.Max(0, r - _bufferingLine.Margin.Left) : double.PositiveInfinity;
    }

    /// <summary>Re-places the notice line (shown or not) for a view above it that changed height (the ready block).</summary>
    public void PlaceNotice()
    {
        if (!_closed) _notice?.MoveTo(NoticeTop());
    }

    /// <summary>The window is (true) or isn't full screen: the bar's full-screen button follows.</summary>
    public void SetFullscreen(bool fullscreen) => _bar?.SetFullscreen(fullscreen);

    /// <summary>
    /// M9: the chapter ticks on the bar's line, as start / duration for each chapter after 0; empty hides them. Live only (no
    /// bar otherwise). UI thread.
    /// </summary>
    public void SetChapters(IReadOnlyList<double> fractions) => _bar?.SetChapters(fractions);
    public event Action<Chip>? ChipClicked;
    public event Action? WatchAgainClicked;
    public event Action? PlayNextClicked;
    public event Action? RetryClicked;
    public event Action? CloseClicked;

    /// <summary>The Finished card's update link was clicked (M10).</summary>
    public event Action? UpdateClicked;

    /// <summary>The Finished card was just drawn with its update line (M10; UI thread): the window logs the offer as shown.</summary>
    public event Action? UpdateLineShown;

    /// <summary>A scrub on the bar's line (a click, or a drag's release): the position to seek to. Never for an unknown duration.</summary>
    public event Action<TimeSpan>? ScrubCommitted;

    /// <summary>A drag along the bar's line started (true) or ended (false), however it ended (live only; UI thread).</summary>
    public event Action<bool>? ScrubbingChanged;

    /// <summary>
    /// A real pointer move over the window (UI thread): the same filter as the bar's and cursor's (a move with no motion, or
    /// the first one, is none), so OLED care wakes on exactly what shows the bar.
    /// </summary>
    public event Action? RealPointerMove;

    /// <summary>
    /// Every 5 s on the bar's tick, shown or not (live only; UI thread): the window updates the media flyout's timeline
    /// (design M6 "Media keys and the media flyout"), with no timer of its own.
    /// </summary>
    public event Action? TimelineTick;

    /// <summary>A new error line reached the screen (also when not live), on the UI thread.</summary>
    public event Action<string>? ErrorShown;

    /// <summary>Re-renders from the current state, for a change outside the model (the selection behind the paused card's chips).</summary>
    public void Refresh() => QueueRender();

    public void Close()
    {
        if (_closed) return;
        _closed = true;
        _model.Changed -= QueueRender;
        _tick.Stop();
        Subtitles.Close();
        Pictures.Close();
    }

    void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_closed) return;
        // XAML can raise a move with no motion (an element appearing under a still pointer, a layout pass): only a real move
        // counts, or the bar and cursor would never hide.
        // The first event only records where the pointer is: the window appearing under a still pointer raises one.
        // On the root, never the overlay layer: OLED care's shift moves the layer, and a step under a still pointer must not
        // read as a move (it would wake the bar every step). It is a motion test, not a hit test: the layer's own controls
        // (the bar's line and buttons) take their pointer events through XAML's hit testing, which follows the shift.
        var at = e.GetCurrentPoint(_root).Position;
        var last = _lastPointer;
        _lastPointer = at;
        if (last is null || last == at) return;
        _model.PointerMoved();
        RealPointerMove?.Invoke();
    }

    void QueueRender()
    {
        if (_closed || Interlocked.Exchange(ref _renderQueued, 1) == 1) return;
        if (!_queue.TryEnqueue(Render)) Interlocked.Exchange(ref _renderQueued, 0);
    }

    void Render()
    {
        Interlocked.Exchange(ref _renderQueued, 0);
        if (_closed) return;
        var state = _model.State;
        var previous = _last;
        _last = state;
        // The reconnecting line is no error: the title and the log's "error card" line are for real errors (a repeat of the
        // same error after a Retry is new again, since the reconnecting line came between).
        if (!state.Retrying && state.ErrorMessage is { } error && error != previous?.ErrorMessage) ErrorShown?.Invoke(error);
        if (!_live) return;

        // The opening line has its own log line (below): a change of it alone writes no "screen:" line.
        if (previous is null || state with { OpeningLine = null } != previous with { OpeningLine = null })
            AppLog.Info($"screen: card={state.Card} bar={(state.BarVisible ? "shown" : "hidden")} " +
                $"cursor={(state.CursorVisible ? "shown" : "hidden")} buffering={(state.BufferingLine ? "shown" : "hidden")}" +
                $"{(state.Retrying ? " retrying (Retry disabled)" : "")}" +
                $"{(state.SetupCard ? " first-run card up" : "")}" +
                $"{(state.UpdateCard ? " update card up" : "")}" +
                $"{(state.Notice is { } n ? $" notice=\"{n}\"" : "")}");

        // One card at a time (Error > the first-run card > Finished and Paused; the model hides the first-run card under an
        // error). While it shows, the Finished or Paused card waits under it, undrawn; the model and the keys are unchanged.
        // The buffering line and the notice line (not cards) still show, below it.
        if (state.OpeningLine != previous?.OpeningLine)
            AppLog.Info($"opening line: {state.OpeningLine ?? "hidden"}");

        FirstRun.SetShown(state.SetupCard);
        // M10: the update card takes the first-run card's corner and precedence (the app never opens both).
        Update.SetShown(state.UpdateCard);
        bool cornerCard = state.SetupCard || state.UpdateCard;
        RenderCard(cornerCard ? state with { Card = Card.None } : state);
        // One line in that place: "Buffering…" (playback starved) or the opening line (an open waiting), never both.
        var waitLine = state.WaitLine;
        PlaceBufferingLine(belowSetup: cornerCard && waitLine is not null);
        if (waitLine is not null) StatusOverlay.SetLineText(_bufferingLine!, waitLine);
        _bufferingLine!.Visibility = waitLine is not null ? Visibility.Visible : Visibility.Collapsed;

        _bar!.Show(state.BarVisible);
        Subtitles.SetBottomOffset(state.BarVisible ? BottomBar.ControlsHeight : 0);
        // The tick keeps running (the flyout's timeline): it updates the bar's times only while the bar shows.
        _barShown = state.BarVisible;
        // The picture subtitles follow the bar as the line does: the window re-places them for the bar just drawn.
        if (state.BarVisible != previous?.BarVisible) BarShownChanged?.Invoke();
        if (state.BarVisible && previous is not { BarVisible: true }) UpdateTimes();

        // The notice is not a card: with the first-run card up it shows below it (and below the buffering line there).
        var notice = (Notice: state.Notice, Spot: NoticePlacement.For(state));
        if (notice != _shownNotice)
        {
            _shownNotice = notice;
            _notice!.Show(notice.Notice, NoticeTop());
        }
        else _notice!.MoveTo(NoticeTop());

        _root.SetCursorVisible(state.CursorVisible);
    }

    /// <summary>The buffering line in its own place, or under the first-run card (on the card's text edge) while that shows.</summary>
    void PlaceBufferingLine(bool belowSetup)
    {
        if (_bufferingLine is null) return;
        _bufferingBelowSetup = belowSetup;
        _bufferingLine.Margin = belowSetup
            ? new Thickness(FirstRunCard.Left, SetupCornerBottom + 24, _bufferingMargin.Right, _bufferingMargin.Bottom)
            : _bufferingMargin;
        LimitBufferingLine(); // its left moved
    }

    /// <summary>The ready screen's laid-out bottom while it shows, else null (set by the window when it makes one).</summary>
    public Func<double?> ReadyBottom { get; set; } = () => null;

    /// <summary>The space between the paused card's last line and the notice under it.</summary>
    const double NoticeGap = 24;

    /// <summary>
    /// The notice's top: the cards' top alone; under the paused card, below its laid-out bottom (never above the old fixed
    /// place); under the buffering line, its fixed place. With the first-run card up: below the card, as the buffering line
    /// is (<see cref="PlaceBufferingLine"/>), and under the buffering line by the same step as in its own place when both show.
    /// </summary>
    double NoticeTop()
    {
        double belowSetup = Math.Ceiling(SetupCornerBottom + NoticeGap);
        return _shownNotice.Spot switch
        {
            NoticeSpot.BelowCard => _cardKind == Card.Paused && _card is { } card
                ? Math.Max(NoticeLine.TopBelowCard, Math.Ceiling(card.Bottom + NoticeGap))
                : NoticeLine.TopBelowCard,
            NoticeSpot.BelowBuffering => NoticeLine.TopBelowCard,
            NoticeSpot.BelowSetupCard => belowSetup,
            NoticeSpot.BelowSetupCardAndBuffering => belowSetup + (NoticeLine.TopBelowCard - _bufferingMargin.Top),
            // M6: a drop's notice can come while the error or Finished card, or the ready screen, holds the cards' top:
            // below the card, as under the paused card; below the ready block, as below the first-run card.
            _ => _cardKind is Card.Error or Card.Finished && _card is { } shown
                ? Math.Max(NoticeLine.TopBelowCard, Math.Ceiling(shown.Bottom + NoticeGap))
                : ReadyBottom() is { } ready ? Math.Ceiling(ready + NoticeGap) : NoticeLine.Top,
        };
    }

    void RenderCard(ScreenState state)
    {
        var chips = state.Card == Card.Paused ? _chips() : [];
        var title = state.Card is Card.Paused or Card.Finished ? _title() : null;
        var upNext = state.Card == Card.Finished ? _upNext() : null;
        var update = state.Card == Card.Finished ? _updateLine?.Invoke() : null;
        var error = state.Card == Card.Error ? state.ErrorMessage : null;
        bool retrying = state.Card == Card.Error && state.Retrying;
        bool canRetry = state.Card == Card.Error && _canRetry();
        if (state.Card == _cardKind && error == _cardError && retrying == _cardRetrying && canRetry == _cardCanRetry
            && chips.SequenceEqual(_cardChips) && ReferenceEquals(title, _cardTitle) && upNext == _cardUpNext
            && update == _cardUpdate) return;
        _cardKind = state.Card;
        _cardChips = chips;
        _cardTitle = title;
        _cardUpNext = upNext;
        _cardUpdate = update;
        _cardError = error;
        _cardRetrying = retrying;
        _cardCanRetry = canRetry;
        switch (state.Card)
        {
            case Card.Paused:
                _card!.ShowPaused(title, chips);
                AppLog.Info($"screen: paused card{DescribeTitle(title)} " +
                    $"[{string.Join(" | ", chips.Select(c => c.Text + (c.OpensPanel ? " (opens the panel)" : "")))}]");
                break;
            case Card.Finished:
                var line = CardModel.FinishedLine(title);
                _card!.ShowFinished(line, upNext, update);
                AppLog.Info($"screen: finished card \"{line}\"" +
                    (upNext is null ? " [Watch again | Close]" : $", up next \"{upNext}\" [Play next | Watch again | Close]") +
                    (update is { } u ? $", update line \"{u.Text} · {u.Link}\"" : ""));
                if (update is not null) UpdateLineShown?.Invoke();
                break;
            case Card.Error:
                _card!.ShowError(error ?? "", !canRetry ? RetryButton.Hidden : retrying ? RetryButton.Disabled : RetryButton.Enabled);
                break;
            default: _card!.Hide(); break;
        }
    }

    /// <summary>For the log: the paused card's title block, or "no title" while it isn't known.</summary>
    internal static string DescribeTitle(TitleInfo? title)
    {
        if (title is null) return ", no title";
        var episode = CardModel.EpisodeLine(title) is { } e ? $" · {e}" : "";
        var synopsis = string.IsNullOrWhiteSpace(title.Synopsis) ? "no synopsis" : $"synopsis {title.Synopsis.Length} chars";
        return $", title \"{title.Title}\"{episode} · {synopsis}";
    }

    void OnRightTimeClicked()
    {
        _showTotal = !_showTotal;
        AppLog.Info($"bar: right time shows the {(_showTotal ? "total" : "remaining")} time");
        UpdateTimes();
    }

    /// <summary>The duration when known (the line exists), else null.</summary>
    TimeSpan? KnownDuration() => _times() is { Duration: var d } && d > TimeSpan.Zero ? d : null;

    static TimeSpan At(double fraction, TimeSpan duration) => TimeSpan.FromTicks((long)(duration.Ticks * fraction));

    /// <summary>
    /// The line thickens with a thumb and the hovered (or dragged-to) time above it, and the chapter's title above that (M9);
    /// null ends the preview.
    /// </summary>
    void OnScrubHover(double? fraction)
    {
        if (_closed || _bar is null) return;
        if (fraction is not { } f || KnownDuration() is not { } duration)
        {
            _bar.SetScrubPreview(null, null);
            return;
        }
        var at = At(f, duration);
        _bar.SetScrubPreview(f, CardModel.Elapsed(at, duration), _chapterTitleAt?.Invoke(at));
    }

    void OnScrubCommit(double fraction)
    {
        if (_closed || KnownDuration() is not { } duration) return;
        ScrubCommitted?.Invoke(At(fraction, duration));
    }

    /// <summary>The tick (every 250 ms while live): the bar's times while it shows, and every 20th tick <see cref="TimelineTick"/>.</summary>
    void OnTick()
    {
        if (_closed) return;
        if (_barShown) UpdateTimes();
        Tick?.Invoke();
        if (++_ticks % TimelineTicks == 0) TimelineTick?.Invoke();
#if DEBUG
        DevTick?.Invoke();
#endif
    }

    /// <summary>The bar's times and line, from the window's position (a pending seek's target) and duration.</summary>
    void UpdateTimes()
    {
        if (_closed || _bar is null) return;
        if (_times() is not { } t)
        {
            // No item has opened yet: the bar is still whole, at 0:00 with an unknown length (no fill, "--:--", no scrub).
            _bar.SetTimes(BottomBar.OpeningElapsed, null, double.NaN);
            return;
        }
        var (position, duration) = t;
        bool known = duration > TimeSpan.Zero;
        _bar.SetTimes(
            CardModel.Elapsed(position, duration),
            _showTotal ? CardModel.Total(duration) : CardModel.Remaining(position, duration),
            known ? position.TotalSeconds / duration.TotalSeconds : double.NaN);
    }
}
