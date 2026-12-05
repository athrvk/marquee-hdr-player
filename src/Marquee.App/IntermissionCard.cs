using Marquee.Core.Identity;
using Marquee.Core.Screen;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Marquee.App;

/// <summary>The error card's Retry: live, drawn disabled (a Retry is reconnecting), or left out (nothing to reopen).</summary>
enum RetryButton { Enabled, Disabled, Hidden }

/// <summary>
/// The intermission card (design "Paused", "Finished", "Error card"): the 45% black dim over the frame plus the card at the
/// top-left, in the look the owner approved over Dolby Vision in the M1 overlay check (margin 72,64; 14 px semi-bold caption;
/// chips as 1 px white bordered rounded boxes, 13 px semi-bold). Variants: Paused ("PAUSED" and the chips; the language chip
/// opens the panel), Finished ("Finished", Watch again, Close; M6: an "Up next" line and Play next first) and Error (the friendly cause, Retry, Close). The buttons are
/// drawn like the chips; they are not XAML Buttons, so they never take keyboard focus (or Space and Enter) from the window.
/// Its type and button helpers are shared with the ready screen and the first-run card (M5), so every card speaks one style.
/// <para>
/// Two layers: the dim goes on the root, directly above the video layer (the root's child that is or holds the
/// <see cref="MediaPlayerElement"/>), so under the overlay layer and its buffering and subtitle lines, and is never
/// hit-testable; the card's text and buttons go in the overlay layer, above the bottom bar (<see cref="ZIndex"/>), and take
/// clicks, so a click on the card never reaches the picture.
/// M5 adds what's playing: the paused card's title block and the Finished line's title. UI thread only.
/// </para>
/// <para>
/// M7: while the stats panel shows at the top-right, the card's text keeps to the space left of it (<see cref="KeepLeftOf"/>):
/// every text line stops short of the panel, and the title and the Finished line wrap to two lines instead of running under
/// it. The chips and the buttons are never held: on a narrow window they may run under the panel, but they always draw whole
/// and take their clicks.
/// </para>
/// </summary>
sealed class IntermissionCard
{
    /// <summary>The card's text and buttons: above the bottom bar, below the panel (100).</summary>
    public const int ZIndex = 30;

    readonly Border _dim;
    readonly StackPanel _card;
    /// <summary>A text line's widest while the stats panel shows (<see cref="KeepLeftOf"/>), else null: no limit.</summary>
    double? _textMax;
    /// <summary>The card's text lines, each with its own widest (900 px, or none) and whether it wraps to two while held.</summary>
    readonly List<(TextBlock Line, double Max, bool WrapsWhenHeld)> _lines = [];
    /// <summary>The Finished card's update line (M10) while it shows, else null.</summary>
    OfferLine? _updateLine;

    /// <param name="root">The window's root: the dim goes on it, right after the video (full-window, never shifted).</param>
    /// <param name="layer">The overlay layer: the card goes in it.</param>
    public IntermissionCard(Grid root, Grid layer)
    {
        _dim = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0x73, 0, 0, 0)), // 45% of 255
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
        };
        // Directly above the picture, so the overlay layer (the buffering and subtitle lines among it) draws over it.
        var video = root.Children.FirstOrDefault(c =>
            c is MediaPlayerElement || c is Panel panel && panel.Children.OfType<MediaPlayerElement>().Any());
        root.Children.Insert(video is null ? 0 : root.Children.IndexOf(video) + 1, _dim);

        _card = new StackPanel
        {
            Spacing = 10,
            Margin = new Thickness(72, 64, 72, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Background = new SolidColorBrush(Colors.Transparent), // the card's own area takes the click, not the picture
            Visibility = Visibility.Collapsed,
        };
        _card.SizeChanged += (_, _) => SizeChanged?.Invoke();
        Canvas.SetZIndex(_card, ZIndex);
        layer.Children.Add(_card);
    }

    /// <summary>A chip that opens the panel (the language chip) was clicked.</summary>
    public event Action<Chip>? ChipClicked;

    public event Action? WatchAgainClicked;

    /// <summary>The Finished card's Play next (shown only with an "Up next" line).</summary>
    public event Action? PlayNextClicked;

    public event Action? RetryClicked;

    public event Action? CloseClicked;

    /// <summary>The Finished card's update link ("Update…" or "Install…", M10) was clicked.</summary>
    public event Action? UpdateClicked;

    public bool IsShown => _card.Visibility == Visibility.Visible;

    /// <summary>The card's laid-out size changed (a title block arrived, a card was rebuilt): the view re-places the notice line.</summary>
    public event Action? SizeChanged;

    /// <summary>Where the card's text ends, from the window's top (for the notice line below it).</summary>
    public double Bottom => _card.Margin.Top + _card.ActualHeight;

    /// <summary>The widest a title block line runs before it trims (the error line's width).</summary>
    const double TitleMaxWidth = 900;

    /// <summary>
    /// Keeps the card's text left of <paramref name="right"/> (a window x: the stats panel's left edge less the gap), or
    /// lifts the limit for null, so the card is exactly as before. Held, every text line is at most <c>right − 72</c> wide
    /// (it trims, or wraps where it already wraps), and the title and the Finished line wrap to at most two lines before they
    /// trim. The chips row and the button rows are left as they are. A card built later takes the limit in effect.
    /// </summary>
    public void KeepLeftOf(double? right)
    {
        _textMax = right is { } r ? Math.Max(0, r - _card.Margin.Left) : null;
        foreach (var line in _lines) Apply(line);
        _updateLine?.KeepLeftOf(_textMax);
    }

    /// <summary>
    /// A text line of the card, held left of the stats panel while it shows (its <see cref="FrameworkElement.MaxWidth"/>, as
    /// set, is its widest otherwise). Left-aligned, so a held line never centres in a wider card (a button row can be wider
    /// than the held text); its glyphs sit where they did. With <paramref name="wrapsWhenHeld"/>, one line, or up to two before
    /// the ellipsis while held.
    /// </summary>
    TextBlock Text(TextBlock line, bool wrapsWhenHeld = false)
    {
        line.HorizontalAlignment = HorizontalAlignment.Left;
        var entry = (line, line.MaxWidth, wrapsWhenHeld);
        _lines.Add(entry);
        Apply(entry);
        return line;
    }

    void Apply((TextBlock Line, double Max, bool WrapsWhenHeld) entry)
    {
        var (line, max, wraps) = entry;
        line.MaxWidth = _textMax is { } held ? Math.Min(max, held) : max;
        if (!wraps) return;
        line.TextWrapping = _textMax is not null ? TextWrapping.Wrap : TextWrapping.NoWrap;
        line.MaxLines = _textMax is not null ? 2 : 0;
    }

    /// <summary>
    /// "PAUSED", then the title block when <paramref name="title"/> is known (design M5 "The cards with a title"), then the
    /// chips. The block is the M1 mock-up's ramp: the title at 56 px (Display, semi-bold, one line), the episode line at 22 px
    /// (<see cref="CardModel.EpisodeLine"/>; a movie has none), the synopsis at 18 px (at most two lines, then an ellipsis),
    /// each quieter than the one above it. Every line stops at 900 px (or short of the stats panel, where the title wraps to
    /// two lines: <see cref="KeepLeftOf"/>).
    /// </summary>
    public void ShowPaused(TitleInfo? title, IReadOnlyList<Chip> chips)
    {
        Begin();
        _card.Children.Add(Text(Caption("PAUSED")));
        if (title is not null && !string.IsNullOrWhiteSpace(title.Title)) _card.Children.Add(TitleBlock(title));
        if (chips.Count > 0)
        {
            var row = Row();
            // Below a title block the chips step back from the synopsis, as a group of their own.
            if (title is not null) row.Margin = new Thickness(0, 16, 0, 0);
            foreach (var chip in chips) row.Children.Add(BuildChip(chip));
            _card.Children.Add(row);
        }
    }

    /// <summary>The title, episode line and synopsis, set tight under the caption (their own rhythm, not the card's 10 px).</summary>
    StackPanel TitleBlock(TitleInfo title)
    {
        var block = new StackPanel { Margin = new Thickness(0, -2, 0, 0) };
        block.Children.Add(Text(new TextBlock
        {
            Text = title.Title,
            FontFamily = new FontFamily(DisplayFont),
            FontSize = 56,
            FontWeight = FontWeights.SemiBold,
            Foreground = White,
            MaxWidth = TitleMaxWidth,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            LineHeight = 68,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            // The 56 px Display face's side bearing: its stem lines up with the caption and the lines below (as the ready
            // screen's wordmark).
            Margin = new Thickness(-3, 0, 0, 0),
        }, wrapsWhenHeld: true));
        if (CardModel.EpisodeLine(title) is { } episode)
        {
            block.Children.Add(Text(new TextBlock
            {
                Text = episode,
                FontFamily = new FontFamily(DisplayFont),
                FontSize = 22,
                FontWeight = FontWeights.SemiBold,
                Foreground = White,
                Opacity = 0.88,
                MaxWidth = TitleMaxWidth,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap,
                Margin = new Thickness(0, 2, 0, 0),
            }));
        }
        if (!string.IsNullOrWhiteSpace(title.Synopsis))
        {
            block.Children.Add(Text(new TextBlock
            {
                Text = title.Synopsis,
                FontFamily = new FontFamily(TextFont),
                FontSize = 18,
                Foreground = White,
                Opacity = 0.72,
                MaxWidth = TitleMaxWidth,
                TextWrapping = TextWrapping.Wrap,
                MaxLines = 2,
                TextTrimming = TextTrimming.CharacterEllipsis,
                LineHeight = 27,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 12, 0, 0),
            }));
        }
        return block;
    }

    /// <summary>
    /// The Finished card: its line (<see cref="CardModel.FinishedLine"/>: "Finished · Northbound · S1 E3"), Watch again and
    /// Close. M6 (design "Up next"): with <paramref name="upNext"/> (<see cref="CardModel.UpNextLine"/>: "Up next: S1 · E4 ·
    /// Episode name"), that line follows, quieter, and Play next leads the buttons as the primary (the outlined box), with
    /// Watch again and Close as secondaries (the same control without the outline, as the first-run card's Not now). The
    /// buttons never take keyboard focus: the window's Enter, Space and media Play pick Play next while it shows. M10: with
    /// <paramref name="update"/>, one quiet line under the buttons, "Marquee 0.10.1 is available · Update…"
    /// (<see cref="UpdateLine"/>); its link raises <see cref="UpdateClicked"/>.
    /// </summary>
    public void ShowFinished(string line, string? upNext, (string Text, string Link)? update = null)
    {
        Begin();
        var heading = Heading(line);
        heading.MaxWidth = TitleMaxWidth;
        heading.TextTrimming = TextTrimming.CharacterEllipsis;
        _card.Children.Add(Text(heading, wrapsWhenHeld: true));
        if (upNext is null)
        {
            _card.Children.Add(Actions(("Watch again", () => WatchAgainClicked?.Invoke()), ("Close", () => CloseClicked?.Invoke())));
            AddUpdateLine(update);
            return;
        }
        _card.Children.Add(Text(new TextBlock
        {
            Text = upNext,
            FontFamily = new FontFamily(TextFont),
            FontSize = 18,
            Foreground = White,
            Opacity = 0.8,
            MaxWidth = TitleMaxWidth,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            Margin = new Thickness(0, -4, 0, 0), // under the heading, as its second line
        }));
        var row = Row();
        row.Children.Add(Button("Play next", () => PlayNextClicked?.Invoke()));
        row.Children.Add(QuietButton("Watch again", () => WatchAgainClicked?.Invoke()));
        row.Children.Add(QuietButton("Close", () => CloseClicked?.Invoke()));
        _card.Children.Add(row);
        AddUpdateLine(update);
    }

    /// <summary>The Finished card's update line, under the buttons, held left of the stats panel as the text lines are.</summary>
    void AddUpdateLine((string Text, string Link)? update)
    {
        if (update is not { } u) return;
        _updateLine = UpdateLine(u.Text, u.Link, () => UpdateClicked?.Invoke());
        _updateLine.Row.Margin = new Thickness(0, 14, 0, 0); // a step below the buttons: a quiet line of its own
        _card.Children.Add(_updateLine.Row);
        _updateLine.KeepLeftOf(_textMax);
    }

    /// <summary>
    /// The quiet update line (M10) of the ready screen and the Finished card: "Marquee 0.10.1 is available ·" at 14 px,
    /// dimmer than the links, then the link ("Update…" or "Install…") in the screen's <see cref="HoverStyle"/>, as the ready
    /// screen's links are drawn. The text wraps before the link while held left of the stats panel.
    /// </summary>
    internal sealed class OfferLine
    {
        readonly TextBlock _text;

        public OfferLine(string text, string link, Action clicked)
        {
            Row = new Grid { HorizontalAlignment = HorizontalAlignment.Left };
            // A star column for the text, so it wraps before the link when the row is held narrower; unheld it sizes to fit.
            Row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _text = new TextBlock
            {
                Text = text + " ·",
                FontFamily = new FontFamily(TextFont),
                FontSize = 14,
                Foreground = White,
                Opacity = 0.55, // under the links' 70% (0.8 inside the hover style's 88%)
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.NoWrap,
            };
            Row.Children.Add(_text);
            var label = new TextBlock
            {
                Text = link,
                FontFamily = new FontFamily(TextFont),
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                CharacterSpacing = 20,
                Foreground = White,
                Opacity = 0.8, // as the ready screen's links
            };
            var box = new Border
            {
                Padding = new Thickness(6, 3, 6, 3),
                Margin = new Thickness(2, -3, 0, -3), // the tint's padding never moves the line's baseline
                VerticalAlignment = VerticalAlignment.Center,
                Child = new StackPanel { Children = { label } },
            };
            Clickable(box, clicked);
            Grid.SetColumn(box, 1);
            Row.Children.Add(box);
        }

        public Grid Row { get; }

        /// <summary>Holds the line within <paramref name="width"/> (the text wraps), or lifts the limit for null.</summary>
        public void KeepLeftOf(double? width)
        {
            Row.MaxWidth = width ?? double.PositiveInfinity;
            _text.TextWrapping = width is null ? TextWrapping.NoWrap : TextWrapping.Wrap;
        }
    }

    internal static OfferLine UpdateLine(string text, string link, Action clicked) => new(text, link, clicked);

    /// <summary>
    /// The friendly one-line cause (never an exception type name), with Retry and Close. While a Retry reconnects, the line
    /// is "Reconnecting…" and Retry is drawn disabled (dimmed, takes no click); with nothing to reopen it is left out. Close
    /// is always live.
    /// </summary>
    public void ShowError(string message, RetryButton retry)
    {
        Begin();
        var line = Heading(message);
        line.TextWrapping = TextWrapping.Wrap;
        line.MaxWidth = 900;
        _card.Children.Add(Text(line));
        var row = Row();
        if (retry == RetryButton.Enabled) row.Children.Add(Button("Retry", () => RetryClicked?.Invoke()));
        else if (retry == RetryButton.Disabled)
        {
            var disabled = Box("Retry", 14, ButtonPadding);
            HoverStyle.Disable(disabled); // takes no click: the card's own area does, so it never reaches the picture
            row.Children.Add(disabled);
        }
        row.Children.Add(Button("Close", () => CloseClicked?.Invoke()));
        _card.Children.Add(row);
    }

    public void Hide()
    {
        _card.Children.Clear();
        _lines.Clear();
        _updateLine = null;
        _card.Visibility = Visibility.Collapsed;
        _dim.Visibility = Visibility.Collapsed;
    }

    void Begin()
    {
        _card.Children.Clear();
        _lines.Clear();
        _updateLine = null;
        _dim.Visibility = Visibility.Visible;
        _card.Visibility = Visibility.Visible;
    }

    internal static Brush White => new SolidColorBrush(Colors.White);
    internal static Brush Outline => new SolidColorBrush(Color.FromArgb(0x9E, 255, 255, 255)); // 62% white: the outline recedes, the label leads
    internal const string TextFont = "Segoe UI Variable Text"; // the optical sizes: Text for 13-14 px, Display for the 22 px line
    internal const string DisplayFont = "Segoe UI Variable Display";

    /// <summary>The M1 caption: 14 px semi-bold, 80% opacity.</summary>
    internal static TextBlock Caption(string text) => new()
    {
        Text = text,
        FontFamily = new FontFamily(TextFont),
        FontSize = 14,
        FontWeight = FontWeights.SemiBold,
        CharacterSpacing = 80,
        Foreground = White,
        Opacity = 0.8,
    };

    /// <summary>The card's one line for Finished and Error: the M1 card's 22 px line, semi-bold, in the Display optical size.</summary>
    internal static TextBlock Heading(string text) => new()
    {
        Text = text,
        FontFamily = new FontFamily(DisplayFont),
        FontSize = 22,
        FontWeight = FontWeights.SemiBold,
        Foreground = White,
    };

    static StackPanel Row() => new() { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 6, 0, 0) };

    /// <summary>A chip as in the M1 card; the one that opens the panel takes clicks, drawn in the screen's <see cref="HoverStyle"/>.</summary>
    Border BuildChip(Chip chip)
    {
        var box = Box(chip.Text, 13, new Thickness(10, 4, 10, 4));
        if (!chip.OpensPanel)
        {
            box.IsHitTestVisible = false;
            return box;
        }
        Clickable(box, () => ChipClicked?.Invoke(chip));
        return box;
    }

    static StackPanel Actions(params (string Text, Action Click)[] actions)
    {
        var row = Row();
        foreach (var (text, click) in actions) row.Children.Add(Button(text, click));
        return row;
    }

    internal static readonly Thickness ButtonPadding = new(16, 6, 16, 6);

    internal static Border Button(string text, Action click)
    {
        var box = Box(text, 14, ButtonPadding);
        Clickable(box, click);
        return box;
    }

    /// <summary>A secondary button: <see cref="Button"/> without the outline (it keeps the 1 px, so a row of both lines up).</summary>
    internal static Border QuietButton(string text, Action click)
    {
        var box = Box(text, 14, ButtonPadding);
        box.BorderBrush = new SolidColorBrush(Color.FromArgb(0x00, 255, 255, 255));
        Clickable(box, click);
        return box;
    }

    internal static Border Box(string text, double size, Thickness padding) => new()
    {
        BorderBrush = Outline,
        BorderThickness = new Thickness(1),
        CornerRadius = HoverStyle.Corner,
        Padding = padding,
        Child = new TextBlock
        {
            Text = text,
            FontFamily = new FontFamily(TextFont),
            FontSize = size,
            FontWeight = FontWeights.SemiBold,
            CharacterSpacing = 20,
            Foreground = White,
        },
    };

    /// <summary>Takes clicks and draws itself in the screen's <see cref="HoverStyle"/>, as the bar's buttons.</summary>
    internal static void Clickable(Border box, Action click)
    {
        HoverStyle.Attach(box);
        box.Tapped += (_, e) =>
        {
            e.Handled = true;
            click();
        };
    }
}
