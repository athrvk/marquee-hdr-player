using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Marquee.App;

/// <summary>
/// The ready screen (design M5 "Launched with no source"): Marquee launched with nothing to play (the Start menu, right after
/// install). The window's black, and on the cards' grid (72,64) a calm block: the "Marquee" wordmark (56 px, Display,
/// semi-bold, tracked in slightly as display type is), the one line, "Play something in Stremio, or drop a video here" (18 px,
/// Text, softer), and after a pause two quiet text links in a row (a glyph and the label, dimmer still) in the screen's
/// <see cref="HoverStyle"/>: "Open file" (M6: Windows' file picker) and "Setup", which reopens the first-run card. The
/// first-run card takes this place while it is open (<see cref="Hide"/>, then <see cref="Show"/>). Only the text and the
/// links take the pointer: a click anywhere else reaches the picture layer as before (a double-click still toggles full
/// screen). While the stats panel shows, the block keeps left of it (<see cref="KeepLeftOf"/>). M10: an update offer adds a
/// quiet line under the links (<see cref="SetUpdateLine"/>). UI thread only.
/// </summary>
sealed class ReadyScreen
{
    /// <summary>Above the picture; below the bottom bar (20), the cards (30, <see cref="FirstRunCard.ZIndex"/>) and the panel.</summary>
    public const int ZIndex = 5;

    public const string Line = "Play something in Stremio, or drop a video here";

    readonly StackPanel _panel;
    readonly TextBlock _wordmark;
    readonly TextBlock _line;
    readonly Border _updateHolder;
    IntermissionCard.OfferLine? _update;
    (string Text, string Link)? _updateShown;
    double? _keepLeftOf;

    public ReadyScreen(Grid root)
    {
        _panel = new StackPanel
        {
            Margin = new Thickness(72, 64, 72, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Visibility = Visibility.Collapsed,
        };
        _wordmark = new TextBlock
        {
            Text = "Marquee",
            FontFamily = new FontFamily(IntermissionCard.DisplayFont),
            FontSize = 56,
            FontWeight = FontWeights.SemiBold,
            CharacterSpacing = -15, // display type, tracked in a touch
            Foreground = IntermissionCard.White,
            Opacity = 0.96,
            // The Display face's side bearing at 56 px: pulled left so its stem lines up with the line and the link below.
            Margin = new Thickness(-3, 0, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        _panel.Children.Add(_wordmark);
        _line = new TextBlock
        {
            Text = Line,
            FontFamily = new FontFamily(IntermissionCard.TextFont),
            FontSize = 18,
            Foreground = IntermissionCard.White,
            Opacity = 0.62,
            Margin = new Thickness(0, 8, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left, // held, it never centres under a wider link row
        };
        _panel.Children.Add(_line);
        var links = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            // The links' padding is pulled back, so the first glyph lines up with the text above.
            Margin = new Thickness(-10, 36, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        links.Children.Add(TextLink("", "Open file", () => OpenClicked?.Invoke())); // Segoe Fluent Icons: OpenFile
        links.Children.Add(TextLink("", "Setup", () => SetupClicked?.Invoke()));    // Segoe Fluent Icons: Settings
        _panel.Children.Add(links);
        // M10: the update line goes under the links (SetUpdateLine); this holder keeps its place in the block.
        _updateHolder = new Border { Margin = new Thickness(0, 28, 0, 0), Visibility = Visibility.Collapsed };
        _panel.Children.Add(_updateHolder);
        Canvas.SetZIndex(_panel, ZIndex);
        root.Children.Add(_panel);
        _panel.SizeChanged += (_, _) => SizeChanged?.Invoke();
    }

    /// <summary>The block's laid-out size changed (its line wrapped beside the stats panel): the view re-places a notice below it.</summary>
    public event Action? SizeChanged;

    /// <summary>The Setup link was clicked: the window reopens the first-run card.</summary>
    public event Action? SetupClicked;

    /// <summary>The Open file link was clicked: the window opens Windows' file picker.</summary>
    public event Action? OpenClicked;

    /// <summary>The update line's link ("Update…" or "Install…", M10) was clicked: the window opens the update card.</summary>
    public event Action? UpdateClicked;

    /// <summary>
    /// The quiet update line under the links (M10): "Marquee 0.10.1 is available · Update…", 14 px and dimmer than the
    /// links, the link in the <see cref="HoverStyle"/>. Null text removes it. Set again with the same words, nothing is rebuilt
    /// (a click on it is never lost). It keeps left of the stats panel with the block (<see cref="KeepLeftOf"/>).
    /// </summary>
    public void SetUpdateLine(string? text, string? link)
    {
        (string Text, string Link)? next = text is not null && link is not null ? (text, link) : null;
        if (next == _updateShown) return;
        _updateShown = next;
        if (next is not { } line)
        {
            _update = null;
            _updateHolder.Child = null;
            _updateHolder.Visibility = Visibility.Collapsed;
            return;
        }
        _update = IntermissionCard.UpdateLine(line.Text, line.Link, () => UpdateClicked?.Invoke());
        _update.KeepLeftOf(_keepLeftOf is { } r ? Math.Max(0, r - _panel.Margin.Left) : null);
        _updateHolder.Child = _update.Row;
        _updateHolder.Visibility = Visibility.Visible;
    }

    public bool IsShown => _panel.Visibility == Visibility.Visible;

    /// <summary>The block's laid-out bottom while it shows (the notice line goes below it), else null.</summary>
    public double? Bottom => IsShown ? _panel.Margin.Top + _panel.ActualHeight : null;

    public void Show() => _panel.Visibility = Visibility.Visible;

    public void Hide() => _panel.Visibility = Visibility.Collapsed;

    /// <summary>
    /// Keeps the block's text (the wordmark and the line, which wraps) left of <paramref name="right"/> (a window x: the
    /// stats panel's left edge less the gap), or lifts the limit for null, so the block is exactly as before. The links are
    /// left as they are: on a narrow window they may run under the stats panel, but always take their clicks.
    /// </summary>
    public void KeepLeftOf(double? right)
    {
        double max = right is { } r ? Math.Max(0, r - _panel.Margin.Left) : double.PositiveInfinity;
        _wordmark.MaxWidth = max;
        _line.MaxWidth = max;
        _line.TextWrapping = right is null ? TextWrapping.NoWrap : TextWrapping.Wrap;
        _keepLeftOf = right;
        _update?.KeepLeftOf(right is null ? null : max);
    }

    /// <summary>
    /// A link, not a button: no outline, a glyph and the label (the buttons' 14 px semi-bold), dimmer than the line, with the
    /// hover tint behind it. The row's negative margin pulls the first link's padding back (see the constructor).
    /// </summary>
    static Border TextLink(string glyph, string label, Action clicked)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        content.Children.Add(new TextBlock
        {
            Text = glyph,
            FontFamily = new FontFamily("Segoe Fluent Icons"),
            FontSize = 13,
            Foreground = IntermissionCard.White,
            Opacity = 0.8, // under the hover style's 88%: quieter than the line
            VerticalAlignment = VerticalAlignment.Center,
        });
        content.Children.Add(new TextBlock
        {
            Text = label,
            FontFamily = new FontFamily(IntermissionCard.TextFont),
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            CharacterSpacing = 20,
            Foreground = IntermissionCard.White,
            Opacity = 0.8,
            VerticalAlignment = VerticalAlignment.Center,
        });
        var link = new Border
        {
            Padding = new Thickness(10, 6, 12, 6),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = content,
        };
        IntermissionCard.Clickable(link, clicked);
        return link;
    }
}
