using System.Globalization;
using Marquee.Core.Update;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Marquee.App;

/// <summary>
/// The update card (design M10 "The update card"): the first-run card's panel and type. The 45% dim directly above the
/// picture, then a near-black panel (a 12 px corner and a 12% white hairline) on the cards' 72,64 grid, holding what
/// <see cref="UpdateCardModel"/> gives: the tracked caption ("UPDATE AVAILABLE", "UPDATE READY"), the text lines, while
/// downloading a quiet progress bar, and the buttons in order. The first primary button is the card buttons' outlined box,
/// the rest are the same control without the outline; a button that opens the browser carries " ↗". Every button is a Border
/// in the screen's <see cref="HoverStyle"/>, never a XAML Button, so Space still reaches the window.
/// <para>
/// <see cref="Show"/> fills the card; whether it shows is the screen model's (<see cref="Marquee.Core.Screen.ScreenState.UpdateCard"/>,
/// applied by <see cref="ScreenView"/> through <see cref="SetShown"/>), so an error card hides it. The app never opens it
/// together with the first-run card, and both use the same corner. UI thread only.
/// </para>
/// </summary>
sealed class UpdateCard
{
    /// <summary>As the first-run card: above the intermission card (30), below the panel (100).</summary>
    public const int ZIndex = FirstRunCard.ZIndex;

    const double TextLeft = 72, TextTop = 64, Pad = 28, Hairline = 1;
    const double PanelWidth = 680;
    /// <summary>Where the card's text column ends, from the window's left: the panel less its padding and hairline.</summary>
    const double TextRight = TextLeft + PanelWidth - 2 * (Pad + Hairline);
    const double BarWidth = 360, BarHeight = 6;

    readonly Border _dim;
    readonly Border _panel;
    readonly StackPanel _content;
    /// <summary>The text rows with their own margins: held left of the stats panel by a wider right margin (<see cref="KeepLeftOf"/>).</summary>
    readonly List<(FrameworkElement Row, Thickness Margin)> _textRows = [];
    double _extra;
    bool _shown;
    // While downloading: the progress line (its text up to the number) and the bar's fill.
    TextBlock? _percentLine;
    string _percentPrefix = "";
    Border? _barFill;

    /// <param name="root">The window's root: the dim goes on it, right after the video (full-window, never shifted).</param>
    /// <param name="layer">The overlay layer: the panel goes in it.</param>
    public UpdateCard(Grid root, Grid layer)
    {
        _dim = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0x73, 0, 0, 0)), // 45% of 255, as the first-run card
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
        };
        // Directly above the picture, as the first-run card's dim (over the ready screen's black it changes nothing).
        var video = root.Children.FirstOrDefault(c =>
            c is MediaPlayerElement || c is Panel panel && panel.Children.OfType<MediaPlayerElement>().Any());
        root.Children.Insert(video is null ? 0 : root.Children.IndexOf(video) + 1, _dim);

        _content = new StackPanel();
        _panel = new Border
        {
            Width = PanelWidth,
            Margin = new Thickness(TextLeft - Pad - Hairline, TextTop - Pad - Hairline, 0, 0),
            Padding = new Thickness(Pad),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            CornerRadius = new CornerRadius(12),
            // As the first-run card: near-black at 72%; the panel's own area takes the click, so it never reaches the picture.
            Background = new SolidColorBrush(Color.FromArgb(0xB8, 0x10, 0x10, 0x10)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x1F, 255, 255, 255)), // 12% white hairline
            BorderThickness = new Thickness(Hairline),
            Child = _content,
            Visibility = Visibility.Collapsed,
        };
        _panel.SizeChanged += (_, _) => SizeChanged?.Invoke();
        Canvas.SetZIndex(_panel, ZIndex);
        layer.Children.Add(_panel);
    }

    /// <summary>A button was clicked: what it does.</summary>
    public event Action<UpdateChoice>? Chosen;

    /// <summary>The panel's laid-out size changed (the view places the buffering and notice lines below it).</summary>
    public event Action? SizeChanged;

    public bool IsShown => _panel.Visibility == Visibility.Visible;

    /// <summary>Where the panel ends, from the window's top (for the lines below it).</summary>
    public double Bottom => _panel.Margin.Top + _panel.ActualHeight;

    /// <summary>
    /// Fills the card with <paramref name="content"/> (a new face replaces the old). It shows only while the view says so
    /// (<see cref="SetShown"/>).
    /// </summary>
    public void Show(UpdateCardContent content)
    {
        _content.Children.Clear();
        _textRows.Clear();
        _percentLine = null;
        _barFill = null;

        var caption = IntermissionCard.Caption(content.Caption);
        caption.FontSize = 13;
        caption.CharacterSpacing = 140;
        caption.Opacity = 0.62;
        _content.Children.Add(TextRow(caption));

        for (int i = 0; i < content.Lines.Count; i++)
        {
            bool first = i == 0;
            var line = new TextBlock
            {
                Text = content.Lines[i],
                FontFamily = new FontFamily(IntermissionCard.TextFont),
                FontSize = first ? 18 : 16,
                Foreground = IntermissionCard.White,
                Opacity = first ? 1 : 0.78,
                TextWrapping = TextWrapping.Wrap,
                LineHeight = first ? 26 : 24,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                Margin = new Thickness(0, first ? 22 : 10, 0, 0),
            };
            _content.Children.Add(TextRow(line));
            if (first && content.Percent is { } p)
            {
                _percentLine = line;
                var number = Number(p) + " %";
                _percentPrefix = line.Text.EndsWith(number, StringComparison.Ordinal) ? line.Text[..^number.Length] : line.Text + " ";
            }
        }

        if (content.Percent is { } percent)
        {
            // A quiet bar, never brighter than the text: the outline's 62% white around a 75% white fill.
            _barFill = new Border
            {
                Height = BarHeight - 2,
                HorizontalAlignment = HorizontalAlignment.Left,
                CornerRadius = new CornerRadius(2),
                Background = new SolidColorBrush(Color.FromArgb(0xBF, 255, 255, 255)),
            };
            _content.Children.Add(new Border
            {
                Width = BarWidth,
                Height = BarHeight,
                HorizontalAlignment = HorizontalAlignment.Left,
                CornerRadius = new CornerRadius(BarHeight / 2),
                BorderBrush = IntermissionCard.Outline,
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 16, 0, 0),
                Child = _barFill,
            });
            SetBar(percent);
        }

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 26, 0, 0) };
        bool lit = false;
        foreach (var button in content.Buttons)
        {
            var label = button.External ? button.Label + " ↗" : button.Label;
            var choice = button.Choice;
            void Click() => Chosen?.Invoke(choice);
            if (button.Primary && !lit)
            {
                lit = true;
                actions.Children.Add(IntermissionCard.Button(label, Click));
            }
            else actions.Children.Add(IntermissionCard.QuietButton(label, Click));
        }
        _content.Children.Add(actions);
        ApplyKeepLeft();
        Apply();
    }

    /// <summary>While downloading: the line's percent and the bar (0 to 100); in place, so Cancel never moves under the pointer.</summary>
    public void SetPercent(int percent)
    {
        if (_percentLine is null) return;
        var p = Math.Clamp(percent, 0, 100);
        _percentLine.Text = _percentPrefix + Number(p) + " %";
        SetBar(p);
    }

    /// <summary>Empties the card and hides it (the window closed it).</summary>
    public void Hide()
    {
        _content.Children.Clear();
        _textRows.Clear();
        _percentLine = null;
        _barFill = null;
        Apply();
    }

    /// <summary>From the view: the model says the card shows (true) or not. An empty card never shows.</summary>
    public void SetShown(bool shown)
    {
        _shown = shown;
        Apply();
    }

    /// <summary>
    /// Keeps the card's text left of <paramref name="right"/> (a window x: the stats panel's left edge less the gap), as the
    /// first-run card does: each text row's right margin grows by what the text column runs past it. The panel keeps its width
    /// and the buttons are left as they are. Null restores every margin.
    /// </summary>
    public void KeepLeftOf(double? right)
    {
        _extra = right is { } r ? Math.Max(0, TextRight - r) : 0;
        ApplyKeepLeft();
    }

    void ApplyKeepLeft()
    {
        foreach (var (row, margin) in _textRows)
            row.Margin = new Thickness(margin.Left, margin.Top, margin.Right + _extra, margin.Bottom);
    }

    void Apply()
    {
        var v = _shown && _content.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _panel.Visibility = v;
        _dim.Visibility = v;
    }

    void SetBar(int percent)
    {
        if (_barFill is null) return;
        _barFill.Width = Math.Max(0, (BarWidth - 2) * Math.Clamp(percent, 0, 100) / 100.0);
    }

    T TextRow<T>(T row) where T : FrameworkElement
    {
        _textRows.Add((row, row.Margin));
        return row;
    }

    static string Number(int n) => n.ToString(CultureInfo.InvariantCulture);
}
