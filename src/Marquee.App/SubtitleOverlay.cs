using System.Numerics;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;

namespace Marquee.App;

/// <summary>
/// Draws the current subtitle text over the video in the M1 overlay-check look (the shape the owner approved over Dolby
/// Vision): plain white (SDR reference white, never HDR peak), 32 px, centred at the bottom, wrapping at 1400 px to at most
/// 2 lines (then an ellipsis), no box,
/// with a subtle dark shadow that can only darken. Not hit-testable. Its element is added to the root when constructed, so
/// constructing it after the status overlay and before the panel puts it between them in z-order.
/// </summary>
sealed class SubtitleOverlay
{
    /// <summary>The line's distance from the bottom edge with the bar hidden.</summary>
    const double RestingBottom = 90;

    readonly DispatcherQueue _queue;
    readonly FrameworkElement _host;
    readonly TextBlock _text;
    bool _closed;

    public SubtitleOverlay(Grid root, DispatcherQueue queue)
    {
        _queue = queue;
        (_host, _text) = Build();
        _host.Visibility = Visibility.Collapsed;
        root.Children.Add(_host);
    }

    /// <summary>Shows the text (lines separated by <c>\n</c>), or hides the line for null or empty text. From any thread; ignored once closed.</summary>
    public void Show(string? text)
    {
        if (_closed) return;
        if (_queue.HasThreadAccess) Render(text);
        else _queue.TryEnqueue(() => Render(text));
    }

    /// <summary>
    /// Moves the line up by <paramref name="offset"/> px above its resting place (the bottom bar's controls height while the bar
    /// shows, 0 otherwise). UI thread only.
    /// </summary>
    public void SetBottomOffset(double offset) => _host.Margin = new Thickness(0, 0, 0, RestingBottom + Math.Max(0, offset));

#if DEBUG
    /// <summary>Debug builds only: the line's text as drawn now (null while hidden), for the dev script's state line. UI thread.</summary>
    public string? Text => _host.Visibility == Visibility.Visible ? _text.Text : null;
#endif

    public void Close()
    {
        _closed = true;
        Render(null);
    }

    void Render(string? text)
    {
        if (_closed && text is not null) return;
        _text.Text = text ?? "";
        _host.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    static (FrameworkElement Host, TextBlock Text) Build()
    {
        // The values of OverlayCheck.BuildSubtitle, with the margin and alignment moved to the host.
        var text = new TextBlock
        {
            FontSize = 32,
            Foreground = new SolidColorBrush(Colors.White),
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 1400,
            // At most 2 lines on screen, as cues are (SubtitleText.ToPlain): a long line or a narrow window ends in an ellipsis.
            MaxLines = 2,
            TextTrimming = TextTrimming.CharacterEllipsis,
            IsHitTestVisible = false,
        };
        var shadowHost = new Grid { IsHitTestVisible = false };
        var host = new Grid
        {
            Margin = new Thickness(0, 0, 0, RestingBottom),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            IsHitTestVisible = false,
        };
        host.Children.Add(shadowHost);
        host.Children.Add(text);

        // A soft black shadow from the text's own alpha mask, drawn behind it.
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
        return (host, text);
    }
}
