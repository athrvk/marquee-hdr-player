using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Marquee.App;

/// <summary>
/// The ready screen (design M5 "Launched with no source"): Marquee launched with nothing to play (the Start menu, right after
/// install). The window's black, and on the cards' grid (72,64) a calm block: the "Marquee" wordmark (56 px, Display,
/// semi-bold, tracked in slightly as display type is), the one line, "Play something in Stremio and it opens here" (18 px,
/// Text, softer), and after a pause a quiet "Setup" link (a settings glyph and the label, dimmer still) in the screen's
/// <see cref="HoverStyle"/>, which reopens the first-run card. The first-run card takes this place while it is open
/// (<see cref="Hide"/>, then <see cref="Show"/>). Only the text and the link take the pointer: a click anywhere else reaches
/// the picture layer as before (a double-click still toggles full screen). UI thread only.
/// </summary>
sealed class ReadyScreen
{
    /// <summary>Above the picture; below the bottom bar (20), the cards (30, <see cref="FirstRunCard.ZIndex"/>) and the panel.</summary>
    public const int ZIndex = 5;

    public const string Line = "Play something in Stremio and it opens here";

    readonly StackPanel _panel;

    public ReadyScreen(Grid root)
    {
        _panel = new StackPanel
        {
            Margin = new Thickness(72, 64, 72, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Visibility = Visibility.Collapsed,
        };
        _panel.Children.Add(new TextBlock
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
        });
        _panel.Children.Add(new TextBlock
        {
            Text = Line,
            FontFamily = new FontFamily(IntermissionCard.TextFont),
            FontSize = 18,
            Foreground = IntermissionCard.White,
            Opacity = 0.62,
            Margin = new Thickness(0, 8, 0, 0),
        });
        _panel.Children.Add(SetupLink());
        Canvas.SetZIndex(_panel, ZIndex);
        root.Children.Add(_panel);
    }

    /// <summary>The Setup link was clicked: the window reopens the first-run card.</summary>
    public event Action? SetupClicked;

    public bool IsShown => _panel.Visibility == Visibility.Visible;

    public void Show() => _panel.Visibility = Visibility.Visible;

    public void Hide() => _panel.Visibility = Visibility.Collapsed;

    /// <summary>
    /// A link, not a button: no outline, a settings glyph and the label (the buttons' 14 px semi-bold), dimmer than the line,
    /// with the hover tint behind it. Its padding is pulled back by a negative margin, so the glyph lines up with the text above.
    /// </summary>
    Border SetupLink()
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        content.Children.Add(new TextBlock
        {
            Text = "", // Segoe Fluent Icons: Settings
            FontFamily = new FontFamily("Segoe Fluent Icons"),
            FontSize = 13,
            Foreground = IntermissionCard.White,
            Opacity = 0.8, // under the hover style's 88%: quieter than the line
            VerticalAlignment = VerticalAlignment.Center,
        });
        content.Children.Add(new TextBlock
        {
            Text = "Setup",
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
            Margin = new Thickness(-10, 36, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = content,
        };
        IntermissionCard.Clickable(link, () => SetupClicked?.Invoke());
        return link;
    }
}
