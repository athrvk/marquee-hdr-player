using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using System.Numerics;
using Windows.UI;

namespace Marquee.App;

/// <summary>
/// The bottom bar (design "The screen"): a soft dark gradient along the bottom edge (no solid band), the progress line, the
/// current time on the left, the audio & subtitles and full-screen buttons then the remaining (or total) time on the right. The
/// line is 3 px, easing to 6 px with a round thumb and a time label above the pointer while scrubbing (<see cref="SetScrubPreview"/>).
/// It fades in and out over 200 ms. It only draws and reports: the pointer over the line (or dragging along it) raises <see cref="ScrubHover"/>,
/// and a click on it, or a drag's release, <see cref="ScrubCommit"/>; it never previews or seeks on its own (the owner of the
/// bar sets the preview with <see cref="SetScrubPreview"/>). While shown, only its controls (the line and the two hit boxes) take clicks;
/// the gradient never does, so a click on the rest of the strip still reaches the picture. <see cref="PointerOverChanged"/>
/// reports the pointer over those controls. The type is the M1 overlay check's (14 px semi-bold caption, white no brighter
/// than SDR reference white); the polish is opacity, spacing and easing only, and the scrim and the thumb's halo only darken.
/// The bar is always whole: until the duration is known (an item opening, a stream with no known length) it shows the full
/// track with no fill and "--:--" on the right, both inert: a click on them is swallowed and does nothing (see
/// <see cref="SetTimes"/>). UI thread only.
/// </summary>
sealed class BottomBar
{
    /// <summary>Above the notice line, below the card's text and buttons (and the panel, at 100).</summary>
    public const int ZIndex = 20;
    const double BarHeight = 200; // tall, so the eased scrim has no visible top edge
    const double ThinLine = 3;
    const double ThickLine = 6;
    const double ThumbSize = 14;
    const double ThumbHalo = 26; // the soft dark ring under the thumb: it lifts it off a bright frame by darkening only
    const double LabelWidth = 96;
    const double TitleMaxWidth = 320; // the hovered chapter's title (M9), trimmed with an ellipsis past this
    const double TitleGap = 2; // between the title line and the time under it
    const double TickWidth = 2; // a chapter tick (M9): 2 px, taller than the line in both states so it shows on the fill too
    const double TickHeight = 10;
    const double LineHitHeight = 24;
    const double DragThreshold = 4; // px along the line before a press becomes a drag (less is a click)
    const double TimesRowHeight = 40; // the controls: 40 px tall hit boxes (square for an icon), a 20 px glyph on the row's centre line
    const double ButtonSize = 40;
    const double RowSpacing = 2;
    const double ContentBottom = 18;
    const double SideMargin = 48;
    const double TimePadding = 12;
    const double RestOpacity = HoverStyle.RestOpacity; // the controls (and the current time beside them) at rest
    static readonly Duration Fade = new(TimeSpan.FromMilliseconds(200));
    static readonly TimeSpan Ease = TimeSpan.FromMilliseconds(140); // hover, press and the line's thickening
    const string TextFont = "Segoe UI Variable Text"; // the Text optical size: 14 px captions
    static readonly Thickness DigitsOnCentreLine = new(0, 2, 0, 0); // a centred line box sits the digits 1 px above the icons' centre

    readonly Grid _host;
    readonly Grid _lineArea;
    readonly Border _track;
    readonly Border _fill;
    readonly Ellipse _thumb;
    readonly Ellipse _halo;
    readonly Border _label;
    readonly TextBlock _labelText;
    readonly TextBlock _title;
    readonly Canvas _ticks;
    IReadOnlyList<double> _chapters = [];
    readonly TextBlock _elapsed;
    readonly Border _panelButton;
    readonly Border _rightButton;
    readonly Border _fullscreenButton;
    readonly FontIcon _fullscreenGlyph;
    readonly ToolTip _fullscreenTip;
    readonly TextBlock _right;
    readonly Storyboard _fade;
    readonly DoubleAnimation _fadeAnimation;
    double _fraction = double.NaN;
    double? _preview;
    bool _thick; // the line is drawn thick (scrubbing): its eased change runs once per switch
    readonly HashSet<UIElement> _hovered = [];
    bool _visible;
    // The line's pointer state: inside its bounds; a left press on it not yet released (its pointer and x); a drag (the
    // pressed pointer moved DragThreshold or more, and is captured); and a drag's release committed, so the Tapped that may
    // follow it commits nothing. A drag is only ever set through SetDragging, which raises DragChanged.
    bool _lineInside, _pressed, _dragging, _suppressTap;
    uint _pressId;
    double _pressX;

    public BottomBar(Grid root)
    {
        _host = new Grid
        {
            Height = BarHeight,
            VerticalAlignment = VerticalAlignment.Bottom,
            Opacity = 0,
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
        };

        // The gradient is drawn, never hit: only the line and the two hit boxes take input, so a click on the rest of the
        // strip still reaches the picture (pause, double-click, closing the panel). The host has no background for the same reason.
        // OLED care: it reaches OledView.EdgeBleed past the left, right and bottom edges, so the overlay shift never opens a
        // gap at the window's edge; its stops are placed on the bar's own 200 DIP, so at no shift it looks as before.
        _host.Children.Add(new Border
        {
            Background = Gradient(),
            Margin = new Thickness(-OledView.EdgeBleed, 0, -OledView.EdgeBleed, -OledView.EdgeBleed),
            IsHitTestVisible = false,
        });

        var content = new Grid
        {
            Margin = new Thickness(SideMargin, 0, SideMargin, ContentBottom),
            VerticalAlignment = VerticalAlignment.Bottom,
            RowSpacing = RowSpacing,
        };
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(LineHitHeight) });
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // The line: a taller transparent hit area with the track centred in it; the thumb and the label sit on a canvas
        // over it (the label above the line, outside the hit area: a canvas doesn't clip). Track and fill are drawn 6 px
        // tall and scaled to half height at rest, so going thick is an eased scale (no layout pass) with round caps.
        _track = LineBar(TrackColor); // 28% white: the unplayed part
        _fill = LineBar(Colors.White);
        _fill.HorizontalAlignment = HorizontalAlignment.Left;
        // The thumb fades and grows in under the pointer (it is always laid out, transparent at rest), over a faint dark halo.
        _halo = new Ellipse
        {
            Width = ThumbHalo,
            Height = ThumbHalo,
            Fill = HaloBrush(),
            Opacity = 0,
            OpacityTransition = new ScalarTransition { Duration = Ease },
            IsHitTestVisible = false,
        };
        _thumb = new Ellipse
        {
            Width = ThumbSize,
            Height = ThumbSize,
            Fill = White,
            Opacity = 0,
            Scale = new Vector3(0.5f, 0.5f, 1),
            CenterPoint = new Vector3((float)ThumbSize / 2, (float)ThumbSize / 2, 0),
            OpacityTransition = new ScalarTransition { Duration = Ease },
            ScaleTransition = new Vector3Transition { Duration = Ease },
            IsHitTestVisible = false,
        };
        _labelText = Caption("", opacity: 1);
        _labelText.TextAlignment = TextAlignment.Center;
        _label = new Border
        {
            Width = LabelWidth,
            Child = _labelText,
            Opacity = 0,
            OpacityTransition = new ScalarTransition { Duration = Ease },
            IsHitTestVisible = false,
        };
        // M9: the hovered chapter's title, a line above the time: as wide as its text up to 320 px, then trimmed.
        _title = Caption("", opacity: 0);
        _title.MaxWidth = TitleMaxWidth;
        _title.TextWrapping = TextWrapping.NoWrap;
        _title.TextTrimming = TextTrimming.CharacterEllipsis;
        _title.OpacityTransition = new ScalarTransition { Duration = Ease };
        _title.IsHitTestVisible = false;
        var overlay = new Canvas { IsHitTestVisible = false };
        overlay.Children.Add(_halo);
        overlay.Children.Add(_thumb);
        overlay.Children.Add(_label);
        overlay.Children.Add(_title);
        // M9: the chapter ticks, over the track and the fill and under the thumb; never hit (a click seeks to the pointer).
        _ticks = new Canvas { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        _lineArea = new Grid { Background = new SolidColorBrush(Colors.Transparent) };
        _lineArea.Children.Add(_track);
        _lineArea.Children.Add(_fill);
        _lineArea.Children.Add(_ticks);
        _lineArea.Children.Add(overlay);
        _lineArea.SizeChanged += (_, _) => Layout();
        _lineArea.PointerEntered += OnLinePointerEntered;
        _lineArea.PointerPressed += OnLinePointerPressed;
        _lineArea.PointerMoved += OnLinePointerMoved;
        _lineArea.PointerReleased += OnLinePointerReleased;
        _lineArea.PointerExited += OnLinePointerExited;
        _lineArea.PointerCanceled += OnLinePointerCanceled;
        _lineArea.PointerCaptureLost += OnLinePointerCaptureLost;
        _lineArea.Tapped += OnLineTapped;
        _lineArea.DoubleTapped += (_, e) => e.Handled = true; // its first click committed; the second click commits nothing
        content.Children.Add(_lineArea);

        // The times row: current time left; the panel button, the full-screen button, then the remaining (or total) time, right
        // (owner rulings 5 and 6: the buttons sit before the remaining time, which stays last).
        var times = new Grid { Height = TimesRowHeight };
        times.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        times.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        times.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        times.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _elapsed = Caption("", opacity: RestOpacity);
        _elapsed.VerticalAlignment = VerticalAlignment.Center;
        _elapsed.Margin = DigitsOnCentreLine;
        _elapsed.IsHitTestVisible = false;
        times.Children.Add(_elapsed);

        // The audio & subtitles button (owner pick "C"): the Segoe Fluent subtitles glyph on the row's centre line, with a
        // small speaker nested just off its top-right corner (no backing: the two don't overlap), so the pair reads as one
        // icon: audio and subtitles. The pair is nudged left so it sits optically centred in its square hit box.
        var glyph = new Grid { Width = ButtonSize, Height = ButtonSize };
        glyph.Children.Add(Icon("\uED1E", 20, dx: -4, dy: 0)); // Subtitles
        glyph.Children.Add(Icon("\uE767", 12, dx: 10, dy: -10)); // Volume (a speaker)
        _panelButton = HitBox(glyph, square: true);
        _panelButton.Margin = new Thickness(0, 0, 4, 0);
        _panelButton.Tapped += (_, e) =>
        {
            e.Handled = true;
            if (_visible) PanelButtonClicked?.Invoke();
        };
        TrackHover(_panelButton);
        ToolTipService.SetToolTip(_panelButton, Tip(PanelTip));
        Grid.SetColumn(_panelButton, 1);
        times.Children.Add(_panelButton);

        _right = Caption("", opacity: 1);
        _right.VerticalAlignment = VerticalAlignment.Center;
        _right.Margin = DigitsOnCentreLine;
        // "--:--" (no length yet) is inert but still hit: it takes the click (so it never reaches the picture's pause and
        // full-screen) and does nothing with it, with no highlight and no over-bar state.
        _rightButton = HitBox(_right, square: false, live: () => Known);
        _rightButton.Padding = new Thickness(TimePadding, 0, TimePadding, 0);
        _rightButton.Margin = new Thickness(0, 0, -TimePadding, 0); // the text's right edge lines up with the line's
        _rightButton.Tapped += (_, e) =>
        {
            e.Handled = true;
            if (_visible && Known) RightTimeClicked?.Invoke();
        };
        _rightButton.DoubleTapped += (_, e) =>
        {
            if (!Known) e.Handled = true; // inert: never the window's double-click (known: as before)
        };
        TrackHover(_rightButton, live: () => Known);
        Grid.SetColumn(_rightButton, 3);
        times.Children.Add(_rightButton);

        // The arrows fill their em box corner to corner, so 16 px matches the subtitles box's 20 px in optical weight.
        _fullscreenGlyph = Icon(FullscreenGlyph, 16, dx: 0, dy: 0);
        var fullscreenBox = new Grid { Width = ButtonSize, Height = ButtonSize }; // the same box as the audio & subtitles icon
        fullscreenBox.Children.Add(_fullscreenGlyph);
        _fullscreenButton = HitBox(fullscreenBox, square: true);
        _fullscreenButton.Margin = new Thickness(0, 0, 6, 0);
        _fullscreenButton.Tapped += (_, e) =>
        {
            e.Handled = true;
            if (_visible) FullscreenButtonClicked?.Invoke();
        };
        _fullscreenButton.DoubleTapped += (_, e) => e.Handled = true; // two clicks toggle twice; never the window's double-click
        TrackHover(_fullscreenButton);
        _fullscreenTip = Tip(EnterFullscreenTip);
        ToolTipService.SetToolTip(_fullscreenButton, _fullscreenTip);
        Grid.SetColumn(_fullscreenButton, 2);
        times.Children.Add(_fullscreenButton);
        Grid.SetRow(times, 1);
        content.Children.Add(times);

        _host.Children.Add(content);
        Canvas.SetZIndex(_host, ZIndex);
        root.Children.Add(_host);

        _fadeAnimation = new DoubleAnimation { Duration = Fade, EnableDependentAnimation = false };
        Storyboard.SetTarget(_fadeAnimation, _host);
        Storyboard.SetTargetProperty(_fadeAnimation, "Opacity");
        _fade = new Storyboard();
        _fade.Children.Add(_fadeAnimation);
        _fade.Completed += (_, _) =>
        {
            if (!_visible) _host.Visibility = Visibility.Collapsed;
        };
        // Whole from the start: before any times are given (no item has opened), the unknown-length bar.
        SetTimes(OpeningElapsed, null, double.NaN);
    }

    /// <summary>The current time before an item has opened.</summary>
    public const string OpeningElapsed = "0:00";

    /// <summary>The right-hand time while the length is unknown.</summary>
    public const string UnknownRight = "--:--";

    /// <summary>The panel button was clicked.</summary>
    public event Action? PanelButtonClicked;

    /// <summary>The right-hand time was clicked (remaining ↔ total).</summary>
    public event Action? RightTimeClicked;

    /// <summary>The full-screen button was clicked.</summary>
    public event Action? FullscreenButtonClicked;

    const string PanelTip = "Audio & subtitles (T)";
    const string EnterFullscreenTip = "Full screen (F)";
    const string ExitFullscreenTip = "Exit full screen (F)";
    const string FullscreenGlyph = ""; // FullScreen (Segoe Fluent Icons)
    const string BackToWindowGlyph = ""; // BackToWindow

    /// <summary>The window is (true) or isn't full screen: the button's glyph and tooltip follow.</summary>
    public void SetFullscreen(bool fullscreen)
    {
        _fullscreenGlyph.Glyph = fullscreen ? BackToWindowGlyph : FullscreenGlyph;
        _fullscreenTip.Content = fullscreen ? ExitFullscreenTip : EnterFullscreenTip;
    }

    /// <summary>A tooltip in the dark theme, so it is never a bright box over the picture (DV safety).</summary>
    static ToolTip Tip(string text) => new() { Content = text, RequestedTheme = ElementTheme.Dark };

    /// <summary>
    /// The pointer is over the line (or dragging along it) at this fraction, or left it (null): the preview to show. Not
    /// raised with a fraction for an unknown duration.
    /// </summary>
    public event Action<double?>? ScrubHover;

    /// <summary>
    /// Seek to this fraction: a click on the line (at once), or the release of a drag along it (a drag commits only on
    /// release). A double-click's second click commits nothing. Not raised for an unknown duration.
    /// </summary>
    public event Action<double>? ScrubCommit;

    /// <summary>
    /// The pointer entered (true) or left (false) the bar's controls: the line and the two hit boxes, not the gradient. Raised
    /// on the change only (moving between controls raises nothing), and false when the bar hides while the pointer is over it.
    /// </summary>
    public event Action<bool>? PointerOverChanged;

    /// <summary>A drag along the line started (true) or ended (false), however it ended: released, cancelled or dropped (OLED care's held step).</summary>
    public event Action<bool>? DragChanged;

    /// <summary>The one way the drag state changes: <see cref="DragChanged"/> on each change.</summary>
    void SetDragging(bool dragging)
    {
        if (_dragging == dragging) return;
        _dragging = dragging;
        DragChanged?.Invoke(dragging);
    }

    /// <summary>The gradient's height from the bottom edge.</summary>
    public double Height => BarHeight;

    /// <summary>
    /// The controls' height from the bottom edge (the line, the times row and the margin under them, 84 px): the subtitle line
    /// moves up by this while the bar shows. The gradient above them is not counted: subtitles may sit over it.
    /// </summary>
    public static double ControlsHeight => ContentBottom + LineHitHeight + RowSpacing + TimesRowHeight;

    public bool IsVisible => _visible;

    /// <summary>Shows or hides the bar with a 200 ms fade. Hidden, it takes no clicks.</summary>
    public void Show(bool visible)
    {
        if (visible == _visible) return;
        _visible = visible;
        _host.IsHitTestVisible = visible;
        if (!visible)
        {
            // Hidden, it takes no pointer and no exit events come: no over-bar state, highlight, drag or preview may stick.
            ResetLine();
            ClearHover();
            HoverStyle.Reset(_panelButton);
            HoverStyle.Reset(_rightButton);
            HoverStyle.Reset(_fullscreenButton);
        }
        if (visible) _host.Visibility = Visibility.Visible;
        var from = _host.Opacity; // a fade reversed midway starts where it is
        _fade.Stop();
        _host.Opacity = from;
        _fadeAnimation.From = from;
        _fadeAnimation.To = visible ? 1 : 0;
        _fade.Begin();
    }

    /// <summary>
    /// The times and the played fraction (0..1). A null <paramref name="right"/> or a NaN <paramref name="fraction"/> mean
    /// an unknown duration (an item still opening, or a stream with no known length): the bar stays whole, with the full
    /// track and no fill, and <see cref="UnknownRight"/> on the right, but the line and the right time are inert until the
    /// duration is known: still hit, so a click or double-click on them is swallowed (it never reaches the picture's pause or
    /// full screen), with no hover, no over-bar state, no scrub and no toggle.
    /// </summary>
    public void SetTimes(string elapsed, string? right, double fraction)
    {
        bool known = right is not null && !double.IsNaN(fraction);
        _elapsed.Text = elapsed;
        _right.Text = known ? right! : UnknownRight;
        if (!known)
        {
            // It turns inert under the pointer with no exit: drop its over-bar state and highlight here.
            SetHover(_rightButton, false);
            HoverStyle.Reset(_rightButton);
        }
        _fraction = known ? Math.Clamp(fraction, 0, 1) : double.NaN;
        if (!known) ResetLine(); // the line turns inert (unknown duration): no scrubbing, no preview, not hovered
        Layout();
    }

    /// <summary>The duration is known: the line and the right time act on the pointer (else they are inert).</summary>
    bool Known => !double.IsNaN(_fraction);

    /// <summary>
    /// The scrub preview: the line thickens to 6 px with a thumb at <paramref name="fraction"/> and the label above it; null
    /// ends it. <paramref name="title"/> (M9) is the hovered chapter's title, a line above the time (null: none).
    /// </summary>
    public void SetScrubPreview(double? fraction, string? label, string? title = null)
    {
        _preview = fraction is { } f && !double.IsNaN(f) && !double.IsNaN(_fraction) ? Math.Clamp(f, 0, 1) : null;
        _labelText.Text = label ?? "";
        _title.Text = title ?? "";
        Layout();
    }

    /// <summary>
    /// M9: a tick on the line at each fraction (a chapter's start / the duration, chapters after 0); empty hides them. 2 px
    /// marks in the track's colour (never brighter than the bar over Dolby Vision), in the thin and the thick line alike,
    /// never hit: a click seeks to the pointer as before. Drawn only while the duration is known.
    /// </summary>
    public void SetChapters(IReadOnlyList<double> fractions)
    {
        _chapters = fractions.Where(f => !double.IsNaN(f) && f > 0 && f < 1).ToArray();
        _ticks.Children.Clear();
        foreach (var _ in _chapters)
            _ticks.Children.Add(new Rectangle { Width = TickWidth, Height = TickHeight, Fill = new SolidColorBrush(TrackColor), IsHitTestVisible = false });
        Layout();
    }

    /// <summary>Lays out the line from the stored values (also on a size change: while collapsed the width is 0).</summary>
    void Layout()
    {
        bool known = Known;
        // Always laid out (the whole bar): with an unknown duration the full track shows with no fill. It is still hit (its
        // Tapped and DoubleTapped are always handled, so a click on it never reaches the picture), but inert.

        double width = _lineArea.ActualWidth;
        double height = _lineArea.ActualHeight > 0 ? _lineArea.ActualHeight : LineHitHeight;
        bool scrubbing = known && _preview is not null;
        _fill.Width = known ? width * _fraction : 0;
        PlaceTicks(known, width, height);
        if (scrubbing != _thick)
        {
            // Eased: the line grows from 3 to 6 px about its centre, and the thumb, its halo and the label fade in.
            _thick = scrubbing;
            var lineScale = new Vector3(1, scrubbing ? 1f : (float)(ThinLine / ThickLine), 1);
            _track.Scale = lineScale;
            _fill.Scale = lineScale;
            _thumb.Scale = scrubbing ? Vector3.One : new Vector3(0.5f, 0.5f, 1);
            _thumb.Opacity = _halo.Opacity = scrubbing ? 1 : 0;
        }
        _label.Opacity = scrubbing && !string.IsNullOrEmpty(_labelText.Text) ? 1 : 0;
        _title.Opacity = scrubbing && !string.IsNullOrEmpty(_title.Text) ? 1 : 0;
        if (!scrubbing || _preview is not { } preview) return;
        double x = width * preview;
        Canvas.SetLeft(_thumb, x - ThumbSize / 2);
        Canvas.SetTop(_thumb, (height - ThumbSize) / 2);
        Canvas.SetLeft(_halo, x - ThumbHalo / 2);
        Canvas.SetTop(_halo, (height - ThumbHalo) / 2);
        Canvas.SetLeft(_label, Math.Clamp(x - LabelWidth / 2, 0, Math.Max(0, width - LabelWidth)));
        double labelTop = (height - ThumbSize) / 2 - 28;
        Canvas.SetTop(_label, labelTop);
        if (string.IsNullOrEmpty(_title.Text)) return;
        // The title's own width (measured now: ActualWidth lags a text change), centred on the pointer and kept inside the line.
        _title.Measure(new Windows.Foundation.Size(TitleMaxWidth, double.PositiveInfinity));
        double titleWidth = Math.Min(_title.DesiredSize.Width, TitleMaxWidth);
        Canvas.SetLeft(_title, Math.Clamp(x - titleWidth / 2, 0, Math.Max(0, width - titleWidth)));
        Canvas.SetTop(_title, labelTop - TitleGap - _title.DesiredSize.Height);
    }

    /// <summary>The chapter ticks at their fractions of the line's width, centred on it; hidden with no length (or none).</summary>
    void PlaceTicks(bool known, double width, double height)
    {
        bool shown = known && _chapters.Count > 0 && width > 0;
        _ticks.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        if (!shown) return;
        for (int i = 0; i < _chapters.Count && i < _ticks.Children.Count; i++)
        {
            var tick = _ticks.Children[i];
            Canvas.SetLeft(tick, Math.Clamp(width * _chapters[i] - TickWidth / 2, 0, Math.Max(0, width - TickWidth)));
            Canvas.SetTop(tick, (height - TickHeight) / 2);
        }
    }

    /// <summary>
    /// Counts <paramref name="control"/> in the pointer-over state while the pointer is on it; while <paramref name="live"/>
    /// says no (an inert control), an entry doesn't count.
    /// </summary>
    void TrackHover(UIElement control, Func<bool>? live = null)
    {
        control.PointerEntered += (_, _) =>
        {
            if (live is null || live()) SetHover(control, true);
        };
        control.PointerExited += (_, _) => SetHover(control, false);
        control.PointerCanceled += (_, _) => SetHover(control, false);
    }

    void SetHover(UIElement control, bool over)
    {
        bool before = _hovered.Count > 0;
        if (over && _visible) _hovered.Add(control);
        else _hovered.Remove(control);
        bool after = _hovered.Count > 0;
        if (after != before) PointerOverChanged?.Invoke(after);
    }

    void ClearHover()
    {
        if (_hovered.Count == 0) return;
        _hovered.Clear();
        PointerOverChanged?.Invoke(false);
    }

    /// <summary>The bar is shown with a known duration: the line takes scrubs.</summary>
    bool Scrubbable => _visible && !double.IsNaN(_fraction) && _lineArea.ActualWidth > 0;

    double FractionAt(double x) => Math.Clamp(x / _lineArea.ActualWidth, 0, 1);

    bool InsideLine(Windows.Foundation.Point p) =>
        p.X >= 0 && p.Y >= 0 && p.X <= _lineArea.ActualWidth && p.Y <= _lineArea.ActualHeight;

    /// <summary>The line counts as hovered (keeping the bar up) while the pointer is inside it or dragging along it.</summary>
    void UpdateLineHover() => SetHover(_lineArea, _lineInside || _dragging);

    void OnLinePointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (!Known) return; // inert (no length yet): no hover, no over-bar state; a later move inside it counts once known
        _lineInside = true;
        UpdateLineHover();
    }

    void OnLinePointerPressed(object sender, PointerRoutedEventArgs e)
    {
        _suppressTap = false; // a new press: only a drag's own release suppresses its Tapped
        if (!Scrubbable) return;
        var point = e.GetCurrentPoint(_lineArea);
        if (!point.Properties.IsLeftButtonPressed) return;
        _pressed = true;
        _pressId = e.Pointer.PointerId;
        _pressX = point.Position.X;
    }

    /// <summary>The preview follows the pointer; a left press that moves <see cref="DragThreshold"/> along the line becomes a drag.</summary>
    void OnLinePointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!Scrubbable) return;
        var point = e.GetCurrentPoint(_lineArea);
        if (!_dragging && !_lineInside)
        {
            // Uncaptured, a move reaches the line only from inside it (it can appear under a still pointer with no enter).
            _lineInside = true;
            UpdateLineHover();
        }
        if (_pressed && !_dragging && e.Pointer.PointerId == _pressId)
        {
            if (!point.Properties.IsLeftButtonPressed) _pressed = false; // released where the line never heard it
            else if (Math.Abs(point.Position.X - _pressX) >= DragThreshold && _lineArea.CapturePointer(e.Pointer))
            {
                SetDragging(true); // captured: the moves and the release come here even off the line
                UpdateLineHover();
            }
        }
        ScrubHover?.Invoke(FractionAt(point.Position.X));
    }

    /// <summary>A drag's release commits where it ended (a click's release leaves the commit to <see cref="OnLineTapped"/>).</summary>
    void OnLinePointerReleased(object sender, PointerRoutedEventArgs e)
    {
        _pressed = false;
        if (!_dragging) return;
        e.Handled = true;
        var at = e.GetCurrentPoint(_lineArea).Position;
        _lineInside = InsideLine(at);
        EndDrag();
        _suppressTap = true;
        if (Scrubbable) ScrubCommit?.Invoke(FractionAt(at.X));
        if (!_lineInside) ScrubHover?.Invoke(null); // released off the line: the preview ends
    }

    void OnLinePointerExited(object sender, PointerRoutedEventArgs e)
    {
        _lineInside = false;
        if (_dragging) return; // a drag keeps its preview (and the bar) until its release
        UpdateLineHover();
        if (_visible && Known) ScrubHover?.Invoke(null); // inert: no preview to end
    }

    void OnLinePointerCanceled(object sender, PointerRoutedEventArgs e)
    {
        if (_dragging)
        {
            CancelDrag("the pointer was cancelled");
            return;
        }
        _pressed = _lineInside = false;
        UpdateLineHover();
        if (_visible && Known) ScrubHover?.Invoke(null);
    }

    void OnLinePointerCaptureLost(object sender, PointerRoutedEventArgs e) => CancelDrag("the capture was lost");

    /// <summary>A drag that ends without a release on the line (the window lost the pointer, say): no commit.</summary>
    void CancelDrag(string why)
    {
        _pressed = false;
        if (!_dragging) return;
        AppLog.Info($"bar: scrub drag cancelled ({why}), no seek");
        SetDragging(false);
        _lineInside = false;
        UpdateLineHover();
        ScrubHover?.Invoke(null);
    }

    /// <summary>Ends a drag: no longer dragging (first, so the capture-lost it raises cancels nothing), then the capture goes.</summary>
    void EndDrag()
    {
        SetDragging(false);
        _lineArea.ReleasePointerCaptures();
        UpdateLineHover();
    }

    /// <summary>
    /// The line stops taking the pointer without telling (the bar hid, or the line collapsed for an unknown duration): any
    /// press or drag is dropped without a commit, it is no longer hovered, and the preview ends.
    /// </summary>
    void ResetLine()
    {
        _pressed = _suppressTap = false;
        if (_dragging)
        {
            SetDragging(false);
            _lineArea.ReleasePointerCaptures();
        }
        _lineInside = false;
        SetHover(_lineArea, false);
        if (_preview is null) return;
        _preview = null;
        Layout();
        ScrubHover?.Invoke(null);
    }

    /// <summary>A click on the line seeks there at once. The Tapped that may follow a drag's release does nothing.</summary>
    void OnLineTapped(object sender, TappedRoutedEventArgs e)
    {
        e.Handled = true;
        if (_suppressTap)
        {
            _suppressTap = false;
            return;
        }
        if (!Scrubbable) return;
        ScrubCommit?.Invoke(FractionAt(e.GetPosition(_lineArea).X));
    }

    static Brush White => new SolidColorBrush(Colors.White);

    /// <summary>The unplayed track's colour, 28% white; the chapter ticks (M9) use it too.</summary>
    static Color TrackColor => Color.FromArgb(0x47, 255, 255, 255);

    /// <summary>
    /// The scrim: transparent at the top to about 64% black at the bottom edge on a smoothstep curve, so it has no visible top
    /// edge and is darkest under the controls. It can only darken the picture. The brush spans the bar's height plus the
    /// bleed under the bottom edge (OLED care): the curve ends at the window's edge and holds its darkest past it.
    /// </summary>
    static Brush Gradient()
    {
        const double MaxAlpha = 0.64;
        const double Edge = BarHeight / (BarHeight + OledView.EdgeBleed); // the window's bottom edge, in the brush's span
        var brush = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(0, 1) };
        Color color = default;
        for (int i = 0; i <= 8; i++)
        {
            double t = i / 8.0;
            double s = t * t * (3 - 2 * t);
            color = Color.FromArgb((byte)Math.Round(255 * MaxAlpha * s), 0, 0, 0);
            brush.GradientStops.Add(new GradientStop { Color = color, Offset = t * Edge });
        }
        brush.GradientStops.Add(new GradientStop { Color = color, Offset = 1 });
        return brush;
    }

    /// <summary>The thumb's halo: a soft dark ring from the thumb's edge outwards (it only darkens).</summary>
    static Brush HaloBrush()
    {
        var brush = new RadialGradientBrush();
        brush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0x59, 0, 0, 0), Offset = 0 });
        brush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0x4D, 0, 0, 0), Offset = ThumbSize / ThumbHalo });
        brush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0x00, 0, 0, 0), Offset = 1 });
        return brush;
    }

    /// <summary>A track or the played fill: drawn 6 px with round caps, scaled to 3 px at rest about its centre line.</summary>
    static Border LineBar(Color color) => new()
    {
        Height = ThickLine,
        CornerRadius = new CornerRadius(ThickLine / 2),
        VerticalAlignment = VerticalAlignment.Center,
        Background = new SolidColorBrush(color),
        Scale = new Vector3(1, (float)(ThinLine / ThickLine), 1),
        CenterPoint = new Vector3(0, (float)(ThickLine / 2), 0),
        ScaleTransition = new Vector3Transition { Duration = Ease, Components = Vector3TransitionComponents.Y },
        IsHitTestVisible = false,
    };

    /// <summary>A Segoe Fluent glyph, centred in its box and nudged by (<paramref name="dx"/>, <paramref name="dy"/>) for optical alignment.</summary>
    static FontIcon Icon(string glyph, double size, double dx, double dy) => new()
    {
        Glyph = glyph,
        FontSize = size,
        Foreground = White,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        RenderTransform = new TranslateTransform { X = dx, Y = dy },
        IsHitTestVisible = false,
    };

    /// <summary>
    /// The M1 caption: 14 px semi-bold white, in the Text optical size of Segoe UI Variable, with tabular figures so a
    /// running time never jitters, and a hair of tracking for small light-on-dark type.
    /// </summary>
    static TextBlock Caption(string text, double opacity)
    {
        var caption = new TextBlock
        {
            Text = text,
            FontFamily = new FontFamily(TextFont),
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            CharacterSpacing = 12,
            Foreground = White,
            Opacity = opacity,
        };
        Typography.SetNumeralAlignment(caption, FontNumeralAlignment.Tabular);
        return caption;
    }

    /// <summary>
    /// A clickable area, 40 px tall: square for an icon, as wide as the text for the time. It is drawn in the screen's one
    /// <see cref="HoverStyle"/> (the card buttons' rounded box, tinted under the pointer, deeper on a press, the content coming
    /// up to full white). Not a Button: a Button would take focus and Space. Its handlers only draw: they never mark an event handled.
    /// While <paramref name="live"/> says no, it stays at rest under the pointer (an inert control).
    /// </summary>
    static Border HitBox(UIElement child, bool square, Func<bool>? live = null)
    {
        var box = new Border
        {
            Child = child,
            Height = ButtonSize,
            Width = square ? ButtonSize : double.NaN,
            VerticalAlignment = VerticalAlignment.Center,
        };
        HoverStyle.Attach(box, live);
        return box;
    }
}
