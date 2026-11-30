using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace Marquee.App;

/// <summary>
/// The short notice line (design "Track keys"): "Audio · English · Dolby Atmos", "Subtitles · Off", "Volume 60%" and so on,
/// in the card's position at the top-left, plain white, no box, no dim. When the paused card or the buffering line is showing
/// it sits just under them (<c>belowCard</c>). A new notice replaces the old one at once; null fades it out over 200 ms (the
/// 1.5 s life is the screen model's). Not hit-testable. UI thread only.
/// </summary>
sealed class NoticeLine
{
    /// <summary>Above the buffering and subtitle lines, below the bottom bar.</summary>
    public const int ZIndex = 10;
    const double Top = 64;
    const double TopBelowCard = 148; // clears the paused card (caption and chips) and the buffering line
    static readonly Duration Fade = new(TimeSpan.FromMilliseconds(200));

    readonly TextBlock _text;
    readonly Storyboard _fade;
    readonly DoubleAnimation _fadeAnimation;
    bool _shown;

    public NoticeLine(Grid root)
    {
        _text = new TextBlock
        {
            FontSize = 18, // the size of the "Buffering…" line it shares the corner with
            Foreground = new SolidColorBrush(Colors.White),
            Margin = new Thickness(72, Top, 72, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Opacity = 0,
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
        };
        Canvas.SetZIndex(_text, ZIndex);
        root.Children.Add(_text);

        _fadeAnimation = new DoubleAnimation { Duration = Fade, To = 0, EnableDependentAnimation = false };
        Storyboard.SetTarget(_fadeAnimation, _text);
        Storyboard.SetTargetProperty(_fadeAnimation, "Opacity");
        _fade = new Storyboard();
        _fade.Children.Add(_fadeAnimation);
        _fade.Completed += (_, _) =>
        {
            if (!_shown) _text.Visibility = Visibility.Collapsed;
        };
    }

    /// <summary>Shows <paramref name="text"/> at once (under the card or buffering line when <paramref name="belowCard"/>), or fades out for null.</summary>
    public void Show(string? text, bool belowCard)
    {
        if (text is null)
        {
            if (!_shown) return; // hidden, or already fading out
            _shown = false;
            var from = _text.Opacity;
            _fade.Stop();
            _text.Opacity = from;
            _fadeAnimation.From = from;
            _fade.Begin();
            return;
        }
        _shown = true;
        _fade.Stop();
        _text.Text = text;
        _text.Margin = new Thickness(72, belowCard ? TopBelowCard : Top, 72, 0);
        _text.Opacity = 1;
        _text.Visibility = Visibility.Visible;
    }
}
