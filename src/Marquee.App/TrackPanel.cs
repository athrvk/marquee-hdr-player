using Marquee.Core.Tracks;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.UI;

namespace Marquee.App;

/// <summary>
/// The audio and subtitles panel: a dark translucent sheet on the right listing <see cref="PanelModel.Rows"/> (AUDIO, then
/// SUBTITLES), with a tick on the current choice and a highlight on the focused row. It fades in and out over 200 ms and
/// sits above the subtitle line (its z-index). It only draws and reports: focus moves with <see cref="Move"/>, and a pick
/// (Enter through <see cref="PickFocused"/>, or a click) raises <see cref="Picked"/>; the window acts on it. Its rows can't
/// take keyboard focus, so the window's keyboard accelerators keep the arrow keys and Enter. The type is the M1 overlay
/// check's (the paused card's 14 px semi-bold caption, white text no brighter than the subtitle line: SDR reference white).
/// UI thread only.
/// </summary>
sealed class TrackPanel
{
    static readonly Duration Fade = new(TimeSpan.FromMilliseconds(200));
    const double SheetWidth = 460;

    readonly Grid _sheet;
    readonly StackPanel _list;
    readonly ScrollViewer _scroller;
    readonly Storyboard _fade;
    readonly DoubleAnimation _fadeAnimation;
    readonly List<(Border Row, TextBlock Label)> _rowElements = [];
    IReadOnlyList<PanelRow> _rows = [];
    int _focus = -1;
    bool _shut;

    public TrackPanel(Grid root)
    {
        _list = new StackPanel { Spacing = 2 };
        _scroller = new ScrollViewer
        {
            Content = _list,
            IsTabStop = false,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalAlignment = VerticalAlignment.Center,
        };
        // OLED care: the sheet reaches OledView.EdgeBleed past the top, right and bottom edges, so the overlay shift never
        // opens a gap at the window's edge. Its padding grows by the same, so its left edge and its rows stay where they were.
        const double Bleed = OledView.EdgeBleed;
        _sheet = new Grid
        {
            Width = SheetWidth + Bleed,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Stretch,
            Background = new SolidColorBrush(Color.FromArgb(0xB8, 0, 0, 0)), // 72% black over the picture
            Margin = new Thickness(0, -Bleed, -Bleed, -Bleed),
            Padding = new Thickness(40, 64 + Bleed, 40 + Bleed, 64 + Bleed),
            Opacity = 0,
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
        };
        _sheet.Children.Add(_scroller);
        Canvas.SetZIndex(_sheet, 100); // above the status and subtitle lines (and anything a check mode adds later)
        root.Children.Add(_sheet);

        _fadeAnimation = new DoubleAnimation { Duration = Fade, EnableDependentAnimation = false };
        Storyboard.SetTarget(_fadeAnimation, _sheet);
        Storyboard.SetTargetProperty(_fadeAnimation, "Opacity");
        _fade = new Storyboard();
        _fade.Children.Add(_fadeAnimation);
        _fade.Completed += (_, _) =>
        {
            if (!IsOpen) _sheet.Visibility = Visibility.Collapsed;
        };
    }

    /// <summary>A row was picked (Enter on the focused row, or a click). Only enabled rows are picked.</summary>
    public event Action<PanelRow>? Picked;

    public bool IsOpen { get; private set; }

    public IReadOnlyList<PanelRow> Rows => _rows;

    public void Open(IReadOnlyList<PanelRow> rows)
    {
        if (_shut || IsOpen) return;
        IsOpen = true;
        Render(rows, PanelModel.InitialFocus(rows));
        _sheet.Visibility = Visibility.Visible;
        _sheet.IsHitTestVisible = true;
        Animate(to: 1);
        BringFocusIntoView();
    }

    public void Close()
    {
        if (!IsOpen) return;
        IsOpen = false;
        _sheet.IsHitTestVisible = false;
        if (_shut) return;
        Animate(to: 0);
    }

    /// <summary>New rows while open (a tick moved, or audio became switchable): focus stays put if that row is still enabled.</summary>
    public void Refresh(IReadOnlyList<PanelRow> rows)
    {
        if (_shut || !IsOpen) return;
        var focus = _focus >= 0 && _focus < rows.Count && rows[_focus].Enabled ? _focus : PanelModel.InitialFocus(rows);
        Render(rows, focus);
    }

    public void Move(int delta)
    {
        if (!IsOpen) return;
        SetFocus(PanelModel.MoveFocus(_focus, delta, _rows));
        BringFocusIntoView();
    }

    public void PickFocused()
    {
        if (IsOpen && _focus >= 0 && _focus < _rows.Count && _rows[_focus].Enabled) Picked?.Invoke(_rows[_focus]);
    }

    /// <summary>The window is closing: stop the fade and hide at once; nothing is raised from here on.</summary>
    public void Shutdown()
    {
        _shut = true;
        IsOpen = false;
        Picked = null;
        _fade.Stop();
        _sheet.IsHitTestVisible = false;
        _sheet.Visibility = Visibility.Collapsed;
    }

    void Animate(double to)
    {
        var from = _sheet.Opacity; // a fade reversed midway starts where it is
        _fade.Stop();
        _sheet.Opacity = from;
        _fadeAnimation.From = from;
        _fadeAnimation.To = to;
        _fade.Begin();
    }

    void Render(IReadOnlyList<PanelRow> rows, int focus)
    {
        _rows = rows;
        _list.Children.Clear();
        _rowElements.Clear();
        string? section = null;
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (row.Section != section)
            {
                _list.Children.Add(Caption(row.Section, first: section is null));
                section = row.Section;
            }
            var (element, label) = BuildRow(row, i);
            _rowElements.Add((element, label));
            _list.Children.Add(element);
        }
        SetFocus(focus);
    }

    void SetFocus(int focus)
    {
        _focus = focus;
        for (int i = 0; i < _rowElements.Count; i++)
            HoverStyle.Draw(_rowElements[i].Row, i == focus ? HoverStyle.Look.Hover : HoverStyle.Look.Rest);
    }

    void BringFocusIntoView()
    {
        if (_focus >= 0 && _focus < _rowElements.Count) _rowElements[_focus].Row.StartBringIntoView();
    }

    static Brush White => new SolidColorBrush(Colors.White);

    /// <summary>The section caption, in the paused card's caption style (14 px semi-bold, 80% opacity).</summary>
    static TextBlock Caption(string text, bool first) => new()
    {
        Text = text,
        FontSize = 14,
        FontWeight = FontWeights.SemiBold,
        CharacterSpacing = 80,
        Foreground = White,
        Opacity = 0.8,
        Margin = new Thickness(14, first ? 0 : 28, 0, 8),
        IsHitTestVisible = false,
    };

    (Border Row, TextBlock Label) BuildRow(PanelRow row, int index)
    {
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var tick = new FontIcon
        {
            Glyph = "", // CheckMark
            FontSize = 16,
            Foreground = White,
            Visibility = row.Ticked ? Visibility.Visible : Visibility.Collapsed,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var label = new TextBlock
        {
            Text = row.Label,
            FontSize = row.Label == PanelModel.UnsupportedSubtitlesLabel ? 18 : 20, // the one muted line is a note, not a choice
            FontWeight = row.Ticked ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = White,
            // A disabled row is 45% white in all: its row (never focused) rests at the style's rest opacity around it.
            Opacity = row.Enabled ? 1 : HoverStyle.DisabledOpacity / HoverStyle.RestOpacity,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(label, 1);
        grid.Children.Add(tick);
        grid.Children.Add(label);
        // Drawn in the screen's one HoverStyle, but its highlight is the focus (the pointer moves it, and so do ↑ / ↓), so
        // only a press is drawn from the pointer here: leaving a row keeps its focus highlight.
        var border = new Border
        {
            Child = grid,
            Padding = new Thickness(14, 10, 14, 10),
        };
        HoverStyle.Prepare(border);
        if (row.Enabled)
        {
            border.PointerEntered += (_, _) =>
            {
                if (IsOpen) SetFocus(index);
            };
            border.PointerPressed += (_, _) => HoverStyle.Draw(border, HoverStyle.Look.Press);
            border.PointerReleased += (_, _) => SetFocus(_focus);
            border.PointerExited += (_, _) => SetFocus(_focus);
            border.PointerCanceled += (_, _) => SetFocus(_focus);
            border.Tapped += (_, e) =>
            {
                e.Handled = true;
                if (!IsOpen) return;
                SetFocus(index);
                Picked?.Invoke(row);
            };
        }
        return (border, label);
    }
}
