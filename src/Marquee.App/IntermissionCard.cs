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
/// Two layers: the dim goes directly above the video layer (the root's child that is or holds the
/// <see cref="MediaPlayerElement"/>), under the buffering and subtitle lines, and is never hit-testable; the card's text and
/// buttons sit above the bottom bar (<see cref="ZIndex"/>) and take clicks, so a click on the card never reaches the picture.
/// M5 adds what's playing: the paused card's title block and the Finished line's title. UI thread only.
/// </para>
/// <para>
/// M7: while the stats panel shows at the top-right, the card keeps to the space left of it (<see cref="KeepLeftOf"/>): its
/// width stops short of the panel, and the title and the Finished line wrap to two lines instead of running under it.
/// </para>
/// </summary>
sealed class IntermissionCard
{
    /// <summary>The card's text and buttons: above the bottom bar, below the panel (100).</summary>
    public const int ZIndex = 30;

    readonly Border _dim;
    readonly StackPanel _card;
    /// <summary>The card's widest while the stats panel shows (<see cref="KeepLeftOf"/>), else null: no limit.</summary>
    double? _maxWidth;
    /// <summary>The lines that wrap to two while the card is held left of the stats panel (the title, the Finished line).</summary>
    readonly List<TextBlock> _wrapWhenHeld = [];

    public IntermissionCard(Grid root)
    {
        _dim = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0x73, 0, 0, 0)), // 45% of 255
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
        };
        // Directly above the picture, so the buffering and subtitle lines (added later at the default z-index) draw over it.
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
        root.Children.Add(_card);
    }

    /// <summary>A chip that opens the panel (the language chip) was clicked.</summary>
    public event Action<Chip>? ChipClicked;

    public event Action? WatchAgainClicked;

    /// <summary>The Finished card's Play next (shown only with an "Up next" line).</summary>
    public event Action? PlayNextClicked;

    public event Action? RetryClicked;

    public event Action? CloseClicked;

    public bool IsShown => _card.Visibility == Visibility.Visible;

    /// <summary>The card's laid-out size changed (a title block arrived, a card was rebuilt): the view re-places the notice line.</summary>
    public event Action? SizeChanged;

    /// <summary>Where the card's text ends, from the window's top (for the notice line below it).</summary>
    public double Bottom => _card.Margin.Top + _card.ActualHeight;

    /// <summary>The widest a title block line runs before it trims (the error line's width).</summary>
    const double TitleMaxWidth = 900;

    /// <summary>
    /// Keeps the card's text left of <paramref name="right"/> (a window x: the stats panel's left edge less the gap), or
    /// lifts the limit for null, so the card is exactly as before. Held, the card is at most <c>right − 72</c> wide: every
    /// line stops there (trims, or wraps where it already wraps), and the title and the Finished line wrap to at most two
    /// lines before they trim. A card built later takes the limit in effect.
    /// </summary>
    public void KeepLeftOf(double? right)
    {
        _maxWidth = right is { } r ? Math.Max(0, r - _card.Margin.Left) : null;
        _card.MaxWidth = _maxWidth ?? double.PositiveInfinity;
        foreach (var line in _wrapWhenHeld) ApplyWrap(line);
    }

    /// <summary>One line, or (held left of the stats panel) up to two before the ellipsis.</summary>
    TextBlock WrapWhenHeld(TextBlock line)
    {
        _wrapWhenHeld.Add(line);
        ApplyWrap(line);
        return line;
    }

    void ApplyWrap(TextBlock line)
    {
        bool held = _maxWidth is not null;
        line.TextWrapping = held ? TextWrapping.Wrap : TextWrapping.NoWrap;
        line.MaxLines = held ? 2 : 0;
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
        _card.Children.Add(Caption("PAUSED"));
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
        block.Children.Add(WrapWhenHeld(new TextBlock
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
        }));
        if (CardModel.EpisodeLine(title) is { } episode)
        {
            block.Children.Add(new TextBlock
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
            });
        }
        if (!string.IsNullOrWhiteSpace(title.Synopsis))
        {
            block.Children.Add(new TextBlock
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
            });
        }
        return block;
    }

    /// <summary>
    /// The Finished card: its line (<see cref="CardModel.FinishedLine"/>: "Finished · Northbound · S1 E3"), Watch again and
    /// Close. M6 (design "Up next"): with <paramref name="upNext"/> (<see cref="CardModel.UpNextLine"/>: "Up next: S1 · E4 ·
    /// Episode name"), that line follows, quieter, and Play next leads the buttons as the primary (the outlined box), with
    /// Watch again and Close as secondaries (the same control without the outline, as the first-run card's Not now). The
    /// buttons never take keyboard focus: the window's Enter, Space and media Play pick Play next while it shows.
    /// </summary>
    public void ShowFinished(string line, string? upNext)
    {
        Begin();
        var heading = Heading(line);
        heading.MaxWidth = TitleMaxWidth;
        heading.TextTrimming = TextTrimming.CharacterEllipsis;
        _card.Children.Add(WrapWhenHeld(heading));
        if (upNext is null)
        {
            _card.Children.Add(Actions(("Watch again", () => WatchAgainClicked?.Invoke()), ("Close", () => CloseClicked?.Invoke())));
            return;
        }
        _card.Children.Add(new TextBlock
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
        });
        var row = Row();
        row.Children.Add(Button("Play next", () => PlayNextClicked?.Invoke()));
        row.Children.Add(QuietButton("Watch again", () => WatchAgainClicked?.Invoke()));
        row.Children.Add(QuietButton("Close", () => CloseClicked?.Invoke()));
        _card.Children.Add(row);
    }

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
        _card.Children.Add(line);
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
        _wrapWhenHeld.Clear();
        _card.Visibility = Visibility.Collapsed;
        _dim.Visibility = Visibility.Collapsed;
    }

    void Begin()
    {
        _card.Children.Clear();
        _wrapWhenHeld.Clear();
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
