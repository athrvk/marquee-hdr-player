using System.Numerics;
using Marquee.Core.Update;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;

namespace Marquee.App;

/// <summary>
/// The first-run card (design M5 "First-run card", owner ruling 5), in the M4 language with a designed block: the 45% dim
/// directly above the picture (as the intermission card's), then a quiet near-black panel (a 12 px corner and a 12% white
/// hairline; never a bright slab) whose text sits on the cards' 72,64 grid. Inside, top to bottom:
/// <list type="bullet">
/// <item>the tracked caption "SET UP MARQUEE" with "(once)" at the right;</item>
/// <item>the two steps as a list: light, dimmed numerals in their own column, a semi-bold lead-in ("In Stremio:") and the
/// rest in the body weight; step 2 carries its "Open Default apps" action under the line, and its numeral becomes a ✓ once
/// Marquee is the <c>.m3u</c> default;</item>
/// <item>a hairline, then the auto-HDR consent as a monochrome switch at the row's right (on by default), and (M10) the
/// update check's switch in the same row control, shown only where a check exists;</item>
/// <item>the "Continue watching" note, quieter;</item>
/// <item>Done (the primary: the card buttons' outlined box) and Not now (secondary: the same control without the outline).</item>
/// </list>
/// Over playback it is a layer, not a gate: the window's keys keep working. Every control (the switch included) is a Border
/// in the screen's <see cref="HoverStyle"/>, never a XAML Button, CheckBox or ToggleSwitch: those take keyboard focus (Space
/// would toggle them instead of reaching the window's keys) and draw an accent fill. Its brightest areas are the switch's
/// small fill when on and the text, at the cards' brightness. Whether it shows is the screen model's
/// (<see cref="Marquee.Core.Screen.ScreenState.SetupCard"/>, applied by <see cref="ScreenView"/>). UI thread only.
/// </summary>
sealed class FirstRunCard
{
    /// <summary>Above the intermission card (30), below the panel (100).</summary>
    public const int ZIndex = 50;

    // The copy, exactly as the design gives it (each step is its lead-in and the rest, drawn in two weights).
    public const string CaptionText = "SET UP MARQUEE";
    public const string OnceText = "(once)";
    public const string Step1Lead = "In Stremio:";
    public const string Step1Rest = " Settings → Player → External player → \"M3U Playlist\"";
    public const string Step2Lead = "In Windows:";
    public const string Step2Rest = " make Marquee the app for .m3u files";
    public const string AutoHdrText = "Switch Windows HDR on automatically for HDR and Dolby Vision videos";
    public const string Note = "Stremio's \"Continue watching\" won't update; Marquee remembers where you stopped.";

    // The grid: the text starts on the cards' margin (72,64), inside the panel's padding and hairline.
    const double TextLeft = 72, TextTop = 64, Pad = 28, Hairline = 1;
    const double PanelWidth = 680;
    /// <summary>The column the step numerals sit in, so the steps' lines start together.</summary>
    const double NumeralColumn = 40;
    const string IconFont = "Segoe Fluent Icons";
    const string CheckGlyph = ""; // CheckMark
    const string OpenGlyph = ""; // OpenInNewWindow

    readonly Border _dim;
    readonly Border _panel;
    /// <summary>
    /// The card's text rows (the header, step 1, step 2's line, the consent row, the note) with their own margins: held left
    /// of the stats panel by a wider right margin (<see cref="KeepLeftOf"/>). The buttons are not among them.
    /// </summary>
    readonly List<(FrameworkElement Row, Thickness Margin)> _textRows = [];
    readonly TextBlock _numeral2;
    readonly SwitchRow _autoHdr;
    readonly SwitchRow _updateCheck;

    /// <param name="root">The window's root: the dim goes on it, right after the video (full-window, never shifted).</param>
    /// <param name="layer">The overlay layer: the panel goes in it.</param>
    public FirstRunCard(Grid root, Grid layer)
    {
        _dim = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0x73, 0, 0, 0)), // 45% of 255, as the intermission card
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
        };
        // Directly above the picture, as the intermission card's dim (over the ready screen's black it changes nothing).
        var video = root.Children.FirstOrDefault(c =>
            c is MediaPlayerElement || c is Panel panel && panel.Children.OfType<MediaPlayerElement>().Any());
        root.Children.Insert(video is null ? 0 : root.Children.IndexOf(video) + 1, _dim);

        var content = new StackPanel();
        content.Children.Add(TextRow(Header()));

        content.Children.Add(TextRow(Step(Numeral("1"), Lines(Step1Lead, Step1Rest), margin: new Thickness(0, 28, 0, 0))));

        _numeral2 = Numeral("2");
        var step2 = new StackPanel();
        step2.Children.Add(TextRow(Lines(Step2Lead, Step2Rest)));
        var defaultApps = ActionButton("Open Default apps", OpenGlyph, () => DefaultAppsClicked?.Invoke());
        defaultApps.Margin = new Thickness(0, 14, 0, 0);
        step2.Children.Add(defaultApps);
        content.Children.Add(Step(_numeral2, step2, margin: new Thickness(0, 22, 0, 0)));

        content.Children.Add(new Border
        {
            Height = 1,
            Background = new SolidColorBrush(Color.FromArgb(0x1A, 255, 255, 255)), // 10% white
            Margin = new Thickness(0, 28, 0, 18),
        });

        _autoHdr = new SwitchRow(AutoHdrText, on => AutoHdrChanged?.Invoke(on));
        content.Children.Add(TextRow(_autoHdr.Row));
        // M10: the update check's switch, right under auto-HDR in the same control (hidden where no check exists).
        _updateCheck = new SwitchRow(UpdateText.SwitchLabel, on => UpdateCheckChanged?.Invoke(on));
        _updateCheck.Row.Visibility = Visibility.Collapsed;
        content.Children.Add(TextRow(_updateCheck.Row));

        content.Children.Add(TextRow(new TextBlock
        {
            Text = Note,
            FontFamily = new FontFamily(IntermissionCard.TextFont),
            FontSize = 14,
            Foreground = IntermissionCard.White,
            Opacity = 0.5,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 16, 0, 0),
        }));

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 28, 0, 0) };
        actions.Children.Add(IntermissionCard.Button("Done", () => DoneClicked?.Invoke()));
        actions.Children.Add(IntermissionCard.QuietButton("Not now", () => NotNowClicked?.Invoke()));
        content.Children.Add(actions);

        _panel = new Border
        {
            Width = PanelWidth,
            Margin = new Thickness(TextLeft - Pad - Hairline, TextTop - Pad - Hairline, 0, 0),
            Padding = new Thickness(Pad),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            CornerRadius = new CornerRadius(12),
            // Near-black at 72%: over the ready screen's black a faint lift, over a picture a deep, quiet scrim. The panel's
            // own area takes the click, so it never reaches the picture.
            Background = new SolidColorBrush(Color.FromArgb(0xB8, 0x10, 0x10, 0x10)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x1F, 255, 255, 255)), // 12% white hairline
            BorderThickness = new Thickness(Hairline),
            Child = content,
            Visibility = Visibility.Collapsed,
        };
        _panel.SizeChanged += (_, _) => SizeChanged?.Invoke();
        Canvas.SetZIndex(_panel, ZIndex);
        layer.Children.Add(_panel);
        _autoHdr.On = true;
    }

    public event Action? DefaultAppsClicked;

    /// <summary>The auto-HDR switch changed (the new value); the card has already redrawn it.</summary>
    public event Action<bool>? AutoHdrChanged;

    /// <summary>The update check's switch changed (the new value; M10); the card has already redrawn it.</summary>
    public event Action<bool>? UpdateCheckChanged;

    public event Action? DoneClicked;

    public event Action? NotNowClicked;

    /// <summary>The panel's laid-out size changed (the view places the buffering line below it).</summary>
    public event Action? SizeChanged;

    public bool IsShown => _panel.Visibility == Visibility.Visible;

    /// <summary>Where the panel ends, from the window's top (for the buffering line below it).</summary>
    public double Bottom => _panel.Margin.Top + _panel.ActualHeight;

    /// <summary>The card's left text edge (the cards' margin).</summary>
    public static double Left => TextLeft;

    /// <summary>Where the card's text column ends, from the window's left: the 680 px panel less its padding and hairline.</summary>
    const double TextRight = TextLeft + PanelWidth - 2 * (Pad + Hairline);

    /// <summary>
    /// Keeps the card's text left of <paramref name="right"/> (a window x: the stats panel's left edge less the gap): each
    /// text row's right margin grows by what the text column runs past it, so its lines wrap there. The panel keeps its
    /// 680 px and its backing, and the buttons (Open Default apps, Done, Not now) are left as they are: on a narrow window
    /// they may run under the stats panel, but always draw whole and take their clicks. Null restores every margin (as before).
    /// </summary>
    public void KeepLeftOf(double? right)
    {
        double extra = right is { } r ? Math.Max(0, TextRight - r) : 0;
        foreach (var (row, margin) in _textRows)
            row.Margin = new Thickness(margin.Left, margin.Top, margin.Right + extra, margin.Bottom);
    }

    T TextRow<T>(T row) where T : FrameworkElement
    {
        _textRows.Add((row, row.Margin));
        return row;
    }

    /// <summary>Fills the card before it shows (its visibility is the screen model's, through the view).</summary>
    /// <param name="isDefault">Marquee is the user's <c>.m3u</c> default: step 2's numeral is a ✓.</param>
    /// <param name="autoHdr">The auto-HDR consent in effect.</param>
    /// <param name="updateCheck">
    /// The update check's switch (M10), or null to hide its row: a packaged build, or a Debug build without the dev feed.
    /// </param>
    public void Prepare(bool isDefault, bool autoHdr, bool? updateCheck)
    {
        SetDefault(isDefault);
        _autoHdr.On = autoHdr;
        _updateCheck.Row.Visibility = updateCheck is null ? Visibility.Collapsed : Visibility.Visible;
        if (updateCheck is { } on) _updateCheck.On = on;
    }

    /// <summary>Redraws the update check's switch (the window's answer to a click: what is in effect, after a failed save too).</summary>
    public void SetUpdateCheck(bool on) => _updateCheck.On = on;

    /// <summary>Whether the update check's row shows (set by <see cref="Prepare"/>).</summary>
    public bool UpdateRowShown => _updateCheck.Row.Visibility == Visibility.Visible;

    /// <summary>From the view: shows or hides the card and its dim.</summary>
    public void SetShown(bool shown)
    {
        var v = shown ? Visibility.Visible : Visibility.Collapsed;
        _panel.Visibility = v;
        _dim.Visibility = v;
    }

    public void SetDefault(bool isDefault)
    {
        _numeral2.Text = isDefault ? CheckGlyph : "2";
        _numeral2.FontFamily = new FontFamily(isDefault ? IconFont : IntermissionCard.TextFont);
        _numeral2.FontSize = isDefault ? 16 : 18;
        _numeral2.Opacity = isDefault ? 0.9 : 0.42;
        _numeral2.Margin = new Thickness(0, isDefault ? 2 : 0, 0, 0); // the glyph sits on the line's centre
    }

    /// <summary>The tracked caption, with "(once)" quietly at the right edge.</summary>
    static Grid Header()
    {
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var caption = IntermissionCard.Caption(CaptionText);
        caption.FontSize = 13;
        caption.CharacterSpacing = 140;
        caption.Opacity = 0.62;
        header.Children.Add(caption);
        var once = new TextBlock
        {
            Text = OnceText,
            FontFamily = new FontFamily(IntermissionCard.TextFont),
            FontSize = 13,
            Foreground = IntermissionCard.White,
            Opacity = 0.4,
        };
        Grid.SetColumn(once, 1);
        header.Children.Add(once);
        return header;
    }

    /// <summary>A step's numeral: light and dimmed, in the step line's size and line box, so their baselines meet.</summary>
    static TextBlock Numeral(string number) => new()
    {
        Text = number,
        FontFamily = new FontFamily(IntermissionCard.TextFont),
        FontSize = 18,
        FontWeight = FontWeights.Light,
        Foreground = IntermissionCard.White,
        Opacity = 0.42,
        LineHeight = StepLineHeight,
        LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
    };

    const double StepLineHeight = 26;

    static Grid Step(TextBlock numeral, FrameworkElement body, Thickness margin)
    {
        var row = new Grid { Margin = margin };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(NumeralColumn) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(numeral);
        Grid.SetColumn(body, 1);
        row.Children.Add(body);
        return row;
    }

    /// <summary>A step's line: its lead-in semi-bold, the rest in the body weight, slightly softer.</summary>
    static TextBlock Lines(string lead, string rest)
    {
        var line = new TextBlock
        {
            FontFamily = new FontFamily(IntermissionCard.TextFont),
            FontSize = 18,
            Foreground = IntermissionCard.White,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = StepLineHeight,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
        };
        line.Inlines.Add(new Run { Text = lead, FontWeight = FontWeights.SemiBold });
        line.Inlines.Add(new Run { Text = rest, Foreground = new SolidColorBrush(Color.FromArgb(0xD9, 255, 255, 255)) }); // 85%
        return line;
    }

    /// <summary>
    /// A consent row: its line at the left and a monochrome switch at the right, the whole row one control in the hover style
    /// (a Border, never a ToggleSwitch, so it takes no focus). A click flips <see cref="On"/>, redraws the switch, then calls
    /// the row's action with the new value. Used for auto-HDR and (M10) the update check.
    /// </summary>
    sealed class SwitchRow
    {
        readonly Border _switch;
        readonly Ellipse _knob;
        bool _on;

        public SwitchRow(string text, Action<bool> changed)
        {
            _knob = new Ellipse
            {
                Width = 12,
                Height = 12,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 0, 0),
                TranslationTransition = new Vector3Transition { Duration = HoverStyle.Ease },
            };
            _switch = new Border
            {
                Width = 40,
                Height = 22,
                CornerRadius = new CornerRadius(11),
                BorderThickness = new Thickness(1),
                BackgroundTransition = new BrushTransition { Duration = HoverStyle.Ease },
                VerticalAlignment = VerticalAlignment.Center,
                Child = new Grid { Children = { _knob } },
            };
            var row = new Grid { ColumnSpacing = 24 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new TextBlock
            {
                Text = text,
                FontFamily = new FontFamily(IntermissionCard.TextFont),
                FontSize = 16,
                Foreground = IntermissionCard.White,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
            });
            Grid.SetColumn(_switch, 1);
            row.Children.Add(_switch);
            // The padding is pulled back by a negative margin, so the text and the switch stay on the panel's edges.
            Row = new Border { Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(-10, 0, -10, 0), Child = row };
            IntermissionCard.Clickable(Row, () =>
            {
                On = !_on;
                changed(_on);
            });
            On = false;
        }

        /// <summary>The row (the control).</summary>
        public Border Row { get; }

        /// <summary>The switch's state; setting it redraws the switch.</summary>
        public bool On
        {
            get => _on;
            set
            {
                _on = value;
                // On: a soft white fill with a black knob at the right; off: an outline with a dimmed knob at the left. White
                // no brighter than the cards' text (88% at rest, through the row's hover style).
                _switch.Background = new SolidColorBrush(value ? Colors.White : Color.FromArgb(0x00, 255, 255, 255));
                _switch.BorderBrush = value ? new SolidColorBrush(Colors.White) : IntermissionCard.Outline;
                _knob.Fill = new SolidColorBrush(value ? Colors.Black : Color.FromArgb(0xB0, 255, 255, 255));
                _knob.Translation = new Vector3(value ? 18 : 0, 0, 0);
            }
        }
    }

    /// <summary>The card buttons' outlined box with a trailing glyph (an action that leaves Marquee: it opens Settings).</summary>
    static Border ActionButton(string text, string glyph, Action click)
    {
        var box = IntermissionCard.Box(text, 14, IntermissionCard.ButtonPadding);
        box.HorizontalAlignment = HorizontalAlignment.Left;
        var label = (TextBlock)box.Child;
        box.Child = null;
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        content.Children.Add(label);
        content.Children.Add(new TextBlock
        {
            Text = glyph,
            FontFamily = new FontFamily(IconFont),
            FontSize = 12,
            Foreground = IntermissionCard.White,
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = 0.8,
        });
        box.Child = content;
        IntermissionCard.Clickable(box, click);
        return box;
    }
}
