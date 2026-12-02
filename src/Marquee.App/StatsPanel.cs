using System.Numerics;
using Marquee.Core.Stats;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace Marquee.App;

/// <summary>
/// Stats for nerds (design M7 "The panel"): labelled rows at the top-right (the top-left is the cards', the notice's and
/// the buffering line's, none of which has a backing), in a monospace face at 13 px, white at the
/// controls' rest opacity with the subtitle line's soft dark shadow, and no backing (nothing bright over Dolby Vision). The
/// <c>Speed</c> and <c>Buffer</c> rows carry a 120×18 sparkline of their last samples (white at 60%, 1 px, scaled to the
/// ring's own maximum). Only the <c>[×]</c> button takes the pointer: the rest lets clicks through to the picture, and the
/// panel never takes keys. At z 25: over the bottom bar, under the cards and the track panel. On a narrow window the panel
/// keeps to <see cref="PanelWidthShare"/> of the window's width (at least <see cref="PanelMinWidth"/>), so it never spreads
/// left over the top-left text: a value too long for its column ends in "…". UI thread only.
/// </summary>
sealed class StatsPanel
{
    /// <summary>Between the bottom bar (20) and the intermission card (30): the cards and the track panel cover it.</summary>
    public const int ZIndex = 25;
    const string Font = "Cascadia Mono, Consolas";
    const double TextSize = 13;
    const double TextLineHeight = 18;
    const double GraphWidth = 120, GraphHeight = 18;
    const double GraphOpacity = 0.6;
    /// <summary>A graph row's value is at least this wide, so its graph doesn't move as the figure changes ("12.3 MB/s").</summary>
    const double GraphValueWidth = 92;
    /// <summary>The panel's widest share of the window's width, and the narrowest it is ever held to.</summary>
    const double PanelWidthShare = 0.45, PanelMinWidth = 300;
    /// <summary>
    /// What the label column and the gap take, about: <c>Read-ahead</c> (10 characters at 13 px monospace) and the column
    /// spacing. The rest of the panel's width is the value column's.
    /// </summary>
    const double LabelColumnAllowance = 80 + ColumnGap;
    const double ColumnGap = 12;

    readonly Grid _host;
    readonly Grid _rows;
    readonly Border _close;
    // Each row's two texts, their shadowed hosts, and the value's cell (the value, then the row's graph if it has one). Kept
    // here: an element's Parent reads null until the panel is loaded.
    readonly List<(TextBlock Label, TextBlock Value, Grid LabelHost, Grid ValueHost, StackPanel ValueCell)> _cells = [];
    readonly Polyline _speedLine = NewLine(), _bufferLine = NewLine();
    readonly FrameworkElement _speedGraph, _bufferGraph;
    /// <summary>The value column's widest, from the window's width (no limit until the window has a size).</summary>
    double _valueMaxWidth = double.PositiveInfinity;

    public StatsPanel(Grid root)
    {
        // No background: the host itself is never hit-testable, so a click anywhere but [×] reaches the picture.
        _host = new Grid
        {
            Margin = new Thickness(0, 24, 24, 0),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            RowSpacing = 2,
            Visibility = Visibility.Collapsed,
        };
        _host.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _host.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var glyph = new TextBlock
        {
            Text = "×",
            FontFamily = new FontFamily(Font),
            FontSize = 15,
            Foreground = new SolidColorBrush(Colors.White),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        _close = new Border
        {
            Width = 24,
            Height = 22,
            Child = glyph,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        HoverStyle.Attach(_close);
        ToolTipService.SetToolTip(_close, new ToolTip { Content = "Close (I)", RequestedTheme = ElementTheme.Dark });
        _close.Tapped += (_, e) =>
        {
            e.Handled = true;
            HoverStyle.Reset(_close); // it hides under the pointer: no exit comes
            CloseClicked?.Invoke();
        };
        _close.DoubleTapped += (_, e) => e.Handled = true; // never the window's full-screen double-click
        _host.Children.Add(_close);

        _rows = new Grid { ColumnSpacing = ColumnGap, HorizontalAlignment = HorizontalAlignment.Left }; // columns read left to right
        _rows.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _rows.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetRow(_rows, 1);
        _host.Children.Add(_rows);

        _speedGraph = Graph(_speedLine);
        _bufferGraph = Graph(_bufferLine);

        Canvas.SetZIndex(_host, ZIndex);
        root.Children.Add(_host);
        root.SizeChanged += (_, e) => FitTo(e.NewSize.Width);
        FitTo(root.ActualWidth);
    }

    /// <summary>The <c>[×]</c> button was clicked.</summary>
    public event Action? CloseClicked;

    public bool IsShown { get; private set; }

    public void Show(bool shown)
    {
        IsShown = shown;
        _host.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        if (!shown) HoverStyle.Reset(_close);
    }

    /// <summary>
    /// Draws <paramref name="rows"/> (in order) and the two graphs. Each ring's <see cref="SampleRing.Values"/> is read once.
    /// </summary>
    public void Render(IReadOnlyList<StatsRow> rows, SampleRing speed, SampleRing buffer)
    {
        EnsureRows(rows.Count);
        int speedRow = -1, bufferRow = -1;
        for (int i = 0; i < rows.Count; i++)
        {
            var (label, value, _, _, _) = _cells[i];
            SetText(label, rows[i].Label);
            SetText(value, rows[i].Value);
            if (rows[i].Label == "Speed") speedRow = i;
            else if (rows[i].Label == "Buffer") bufferRow = i;
        }
        PlaceGraph(_speedGraph, _speedLine, speedRow, speed.Values);
        PlaceGraph(_bufferGraph, _bufferLine, bufferRow, buffer.Values);
    }

    void EnsureRows(int count)
    {
        while (_cells.Count < count)
        {
            int row = _cells.Count;
            _rows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = NewText();
            var value = NewText();
            value.TextTrimming = TextTrimming.CharacterEllipsis;
            var labelHost = Shadowed(label);
            var valueHost = Shadowed(value);
            var valueCell = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, IsHitTestVisible = false };
            valueCell.Children.Add(valueHost);
            Grid.SetRow(labelHost, row);
            Grid.SetRow(valueCell, row);
            Grid.SetColumn(valueCell, 1);
            _rows.Children.Add(labelHost);
            _rows.Children.Add(valueCell);
            _cells.Add((label, value, labelHost, valueHost, valueCell));
            LimitValue(_cells[^1]);
        }
        for (int i = 0; i < _cells.Count; i++)
        {
            var shown = i < count ? Visibility.Visible : Visibility.Collapsed;
            _cells[i].LabelHost.Visibility = shown;
            _cells[i].ValueCell.Visibility = shown;
        }
    }

    void PlaceGraph(FrameworkElement graph, Polyline line, int row, IReadOnlyList<double> values)
    {
        if (row < 0)
        {
            graph.Visibility = Visibility.Collapsed;
            return;
        }
        var (_, _, _, valueHost, cell) = _cells[row];
        if (!cell.Children.Contains(graph))
        {
            foreach (var other in _cells)
                if (other.ValueCell.Children.Remove(graph)) other.ValueHost.MinWidth = 0;
            valueHost.MinWidth = GraphValueWidth;
            cell.Children.Add(graph);
            foreach (var each in _cells) LimitValue(each);
        }
        graph.Visibility = Visibility.Visible;
        line.Points = Points(values);
    }

    /// <summary>The window is <paramref name="windowWidth"/> wide: every value's widest follows (nothing before it has a size).</summary>
    void FitTo(double windowWidth)
    {
        if (!(windowWidth > 0)) return;
        _valueMaxWidth = Math.Max(PanelMinWidth, windowWidth * PanelWidthShare) - LabelColumnAllowance;
        foreach (var cell in _cells) LimitValue(cell);
    }

    /// <summary>
    /// A value's widest: the value column's, less the graph and its gap on the row that carries one (never under
    /// <see cref="GraphValueWidth"/> there).
    /// </summary>
    void LimitValue((TextBlock Label, TextBlock Value, Grid LabelHost, Grid ValueHost, StackPanel ValueCell) cell)
    {
        bool graphed = cell.ValueCell.Children.Count > 1;
        cell.Value.MaxWidth = graphed
            ? Math.Max(GraphValueWidth, _valueMaxWidth - GraphWidth - cell.ValueCell.Spacing)
            : _valueMaxWidth;
    }

    /// <summary>
    /// The sparkline's points: the newest sample at the right edge, one step per second back to the ring's length, scaled so
    /// the ring's maximum touches the top (all zero or none: a flat line on the bottom, or nothing). Inset by half the stroke.
    /// </summary>
    static PointCollection Points(IReadOnlyList<double> values)
    {
        var points = new PointCollection();
        if (values.Count == 0) return points;
        double max = 0;
        foreach (var v in values) if (v > max) max = v;
        const double inset = 0.5;
        double step = (GraphWidth - 2 * inset) / (StatsModel.RingLength - 1);
        double right = GraphWidth - inset, bottom = GraphHeight - inset, span = GraphHeight - 2 * inset;
        for (int i = 0; i < values.Count; i++)
        {
            double x = right - (values.Count - 1 - i) * step;
            double v = double.IsFinite(values[i]) && values[i] > 0 ? values[i] : 0;
            double y = max > 0 ? bottom - v / max * span : bottom;
            points.Add(new Windows.Foundation.Point(x, y));
        }
        return points;
    }

    static void SetText(TextBlock text, string value)
    {
        if (text.Text != value) text.Text = value;
    }

    static TextBlock NewText() => new()
    {
        FontFamily = new FontFamily(Font),
        FontSize = TextSize,
        LineHeight = TextLineHeight,
        LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
        Foreground = new SolidColorBrush(Colors.White),
        TextWrapping = TextWrapping.NoWrap,
        IsHitTestVisible = false,
    };

    static Polyline NewLine() => new()
    {
        Stroke = new SolidColorBrush(Colors.White),
        StrokeThickness = 1,
        StrokeLineJoin = PenLineJoin.Round,
        IsHitTestVisible = false,
    };

    static FrameworkElement Graph(Polyline line)
    {
        var canvas = new Canvas
        {
            Width = GraphWidth,
            Height = GraphHeight,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Opacity = GraphOpacity,
        };
        canvas.Children.Add(line);
        return canvas;
    }

    /// <summary>
    /// The text at the controls' rest opacity over a soft black shadow from its own alpha mask (the subtitle line's: opacity
    /// 0.6, blur 6, 2 px down), which can only darken. Neither takes the pointer.
    /// </summary>
    static Grid Shadowed(TextBlock text)
    {
        var shadowHost = new Grid { IsHitTestVisible = false };
        var host = new Grid { IsHitTestVisible = false, Opacity = HoverStyle.RestOpacity };
        host.Children.Add(shadowHost);
        host.Children.Add(text);

        var compositor = ElementCompositionPreview.GetElementVisual(shadowHost).Compositor;
        var shadow = compositor.CreateDropShadow();
        shadow.Color = Colors.Black;
        shadow.Opacity = 0.6f;
        shadow.BlurRadius = 6f;
        shadow.Offset = new Vector3(0, 2, 0);
        shadow.Mask = text.GetAlphaMask();
        var sprite = compositor.CreateSpriteVisual();
        sprite.Shadow = shadow;
        text.SizeChanged += (_, e) => sprite.Size = new Vector2((float)e.NewSize.Width, (float)e.NewSize.Height);
        ElementCompositionPreview.SetElementChildVisual(shadowHost, sprite);
        return host;
    }
}
