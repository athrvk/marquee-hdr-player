using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Marquee.App;

/// <summary>
/// The first-run card (design M5 "First-run card", owner ruling 5), in the M4 card style: the 45% dim directly above the
/// picture, and at the top-left margin (72,64) the caption "SET UP MARQUEE" with "(once)" at the right, the two one-time steps
/// (step 2 with "Open Default apps", and a ✓ once Marquee is the <c>.m3u</c> default), the auto-HDR consent toggle, the
/// "Continue watching" note, then Done and Not now. Over playback it is a layer, not a gate: the window's keys keep working.
/// <para>
/// Every control (the toggle included) is a Border drawn in the screen's <see cref="HoverStyle"/>, never a XAML Button,
/// CheckBox or ToggleSwitch: those take keyboard focus (Space would toggle them instead of reaching the window's keys) and
/// draw an accent fill, which the overlay never uses (white no brighter than SDR reference white keeps it DV-safe). The
/// card's own area takes clicks, so a click on it never reaches the picture. UI thread only.
/// </para>
/// </summary>
sealed class FirstRunCard
{
    /// <summary>Above the intermission card (30), below the panel (100).</summary>
    public const int ZIndex = 50;

    // The copy, exactly as the design gives it.
    public const string CaptionText = "SET UP MARQUEE";
    public const string OnceText = "(once)";
    public const string Step1 = "In Stremio: Settings → Player → External player → \"M3U Playlist\"";
    public const string Step2 = "In Windows: make Marquee the app for .m3u files";
    public const string AutoHdrText = "Switch Windows HDR on automatically for HDR and Dolby Vision videos";
    public const string Note = "Stremio's \"Continue watching\" won't update; Marquee remembers where you stopped.";

    /// <summary>The steps' text: the design's 18 px line, in the Text optical size.</summary>
    const double LineSize = 18;
    /// <summary>The column the step numbers and the toggle's box sit in, so the lines start together.</summary>
    const double NumberColumn = 30;
    const string CheckGlyph = ""; // Segoe Fluent Icons CheckMark
    const string IconFont = "Segoe Fluent Icons";

    readonly Border _dim;
    readonly StackPanel _card;
    readonly TextBlock _step2Done;
    readonly TextBlock _toggleCheck;
    bool _autoHdr;

    public FirstRunCard(Grid root)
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

        _card = new StackPanel
        {
            Spacing = 14,
            Margin = new Thickness(72, 64, 72, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Background = new SolidColorBrush(Colors.Transparent), // the card's own area takes the click, not the picture
            Visibility = Visibility.Collapsed,
        };

        // "SET UP MARQUEE" with "(once)" at the right edge of the card (the width of its longest line).
        var header = new Grid { Margin = new Thickness(0, 0, 0, 4) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(IntermissionCard.Caption(CaptionText));
        var once = IntermissionCard.Caption(OnceText);
        once.Opacity = 0.55;
        once.CharacterSpacing = 20;
        Grid.SetColumn(once, 1);
        header.Children.Add(once);
        _card.Children.Add(header);

        _card.Children.Add(Step("1", StepText(Step1)));

        var step2 = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        step2.Children.Add(StepText(Step2));
        _step2Done = new TextBlock
        {
            Text = CheckGlyph,
            FontFamily = new FontFamily(IconFont),
            FontSize = 15,
            Foreground = IntermissionCard.White,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        step2.Children.Add(_step2Done);
        var defaultApps = IntermissionCard.Button("Open Default apps", () => DefaultAppsClicked?.Invoke());
        defaultApps.VerticalAlignment = VerticalAlignment.Center;
        defaultApps.Margin = new Thickness(8, 0, 0, 0);
        step2.Children.Add(defaultApps);
        _card.Children.Add(Step("2", step2));

        _toggleCheck = new TextBlock
        {
            Text = CheckGlyph,
            FontFamily = new FontFamily(IconFont),
            FontSize = 12,
            Foreground = IntermissionCard.White,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _card.Children.Add(Toggle());

        _card.Children.Add(new TextBlock
        {
            Text = Note,
            FontFamily = new FontFamily(IntermissionCard.TextFont),
            FontSize = 14,
            Foreground = IntermissionCard.White,
            Opacity = 0.62,
            Margin = new Thickness(0, 2, 0, 0),
        });

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 10, 0, 0),
        };
        actions.Children.Add(IntermissionCard.Button("Done", () => DoneClicked?.Invoke()));
        actions.Children.Add(IntermissionCard.Button("Not now", () => NotNowClicked?.Invoke()));
        _card.Children.Add(actions);

        Canvas.SetZIndex(_card, ZIndex);
        root.Children.Add(_card);
    }

    public event Action? DefaultAppsClicked;

    /// <summary>The auto-HDR toggle changed (the new value); the card has already redrawn it.</summary>
    public event Action<bool>? AutoHdrChanged;

    public event Action? DoneClicked;

    public event Action? NotNowClicked;

    public bool IsShown => _card.Visibility == Visibility.Visible;

    /// <param name="isDefault">Marquee is the user's <c>.m3u</c> default: step 2 shows its ✓.</param>
    /// <param name="autoHdr">The auto-HDR consent in effect.</param>
    public void Show(bool isDefault, bool autoHdr)
    {
        SetDefault(isDefault);
        SetAutoHdr(autoHdr);
        _dim.Visibility = Visibility.Visible;
        _card.Visibility = Visibility.Visible;
    }

    public void SetDefault(bool isDefault) =>
        _step2Done.Visibility = isDefault ? Visibility.Visible : Visibility.Collapsed;

    public void Hide()
    {
        _card.Visibility = Visibility.Collapsed;
        _dim.Visibility = Visibility.Collapsed;
    }

    void SetAutoHdr(bool on)
    {
        _autoHdr = on;
        _toggleCheck.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>A step: its number in the number column, then the line.</summary>
    static StackPanel Step(string number, UIElement line)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(new TextBlock
        {
            Text = number,
            Width = NumberColumn,
            FontFamily = new FontFamily(IntermissionCard.TextFont),
            FontSize = LineSize,
            FontWeight = FontWeights.SemiBold,
            Foreground = IntermissionCard.White,
            Opacity = 0.55,
            VerticalAlignment = VerticalAlignment.Center,
        });
        row.Children.Add(line);
        return row;
    }

    static TextBlock StepText(string text) => new()
    {
        Text = text,
        FontFamily = new FontFamily(IntermissionCard.TextFont),
        FontSize = LineSize,
        Foreground = IntermissionCard.White,
        VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>
    /// The consent toggle: a 1 px outlined box like the chips (a ✓ inside when on) and the line beside it, the whole row one
    /// control in the hover style. Its padding is pulled back by a negative margin, so the box sits in the number column.
    /// </summary>
    Border Toggle()
    {
        var box = new Border
        {
            Width = 18,
            Height = 18,
            BorderBrush = IntermissionCard.Outline,
            BorderThickness = new Thickness(1),
            CornerRadius = HoverStyle.Corner,
            Child = _toggleCheck,
            HorizontalAlignment = HorizontalAlignment.Left, // on the numbers' left edge
            VerticalAlignment = VerticalAlignment.Center,
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(new Border { Width = NumberColumn, Child = box, HorizontalAlignment = HorizontalAlignment.Left });
        row.Children.Add(StepText(AutoHdrText));
        var toggle = new Border
        {
            Padding = new Thickness(8, 5, 12, 5),
            Margin = new Thickness(-8, 0, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = row,
        };
        IntermissionCard.Clickable(toggle, () =>
        {
            SetAutoHdr(!_autoHdr);
            AutoHdrChanged?.Invoke(_autoHdr);
        });
        return toggle;
    }
}
