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
    /// <summary>The cards' top: the notice's place when nothing else is in the corner.</summary>
    public const double Top = 64;
    /// <summary>
    /// Clears the buffering line, and the paused card without a title (caption and chips). A taller card (the M5 title
    /// block) pushes it further down: the view passes the card's laid-out bottom (see <see cref="ScreenView"/>).
    /// </summary>
    public const double TopBelowCard = 148;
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
    public void Show(string? text, bool belowCard) => Show(text, belowCard ? TopBelowCard : Top);

    /// <summary>Shows <paramref name="text"/> at once with its top at <paramref name="top"/>, or fades out for null.</summary>
    public void Show(string? text, double top)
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
        MoveTo(top);
        _text.Opacity = 1;
        _text.Visibility = Visibility.Visible;
    }

    /// <summary>
    /// Keeps the line left of <paramref name="right"/> (a window x: the stats panel's left edge less the gap; a longer notice
    /// ends in "…"), or lifts the limit for null.
    /// </summary>
    public void KeepLeftOf(double? right) =>
        _text.MaxWidth = right is { } r ? Math.Max(0, r - _text.Margin.Left) : double.PositiveInfinity;

    /// <summary>Moves the line (shown or not) so its top is at <paramref name="top"/>: the card above it changed height.</summary>
    public void MoveTo(double top)
    {
        if (_text.Margin.Top != top) _text.Margin = new Thickness(72, top, 72, 0);
    }
}
