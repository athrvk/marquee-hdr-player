using Marquee.Core.Playback;
using Marquee.Core.Screen;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Marquee.App;

/// <summary>
/// Feeds <see cref="PlaybackStatus"/> into the <see cref="ScreenModel"/>: the buffering line (the 1 s starvation rule lives in
/// the status) and a source failure's friendly line, which the screen shows as the error card. <see cref="PlaybackStatus.Changed"/>
/// arrives on any thread, possibly under the source's starvation lock: this only queues to the UI thread, and reads the status
/// there. The buffering line itself is drawn by <see cref="ScreenView"/> (with <see cref="BuildBufferingLine"/>), so a card hides it.
/// </summary>
sealed class StatusOverlay
{
    readonly PlaybackStatus _status;
    readonly ScreenModel _screen;
    readonly DispatcherQueue _queue;
    readonly Action<string> _sourceError;
    string? _reported;
    bool _closed;

    /// <param name="sourceError">Called once per new friendly error line, on the UI thread.</param>
    public StatusOverlay(PlaybackStatus status, ScreenModel screen, DispatcherQueue queue, Action<string> sourceError)
    {
        _status = status;
        _screen = screen;
        _queue = queue;
        _sourceError = sourceError;
        status.Changed += OnChanged;
    }

    public void Close()
    {
        _closed = true;
        _status.Changed -= OnChanged;
    }

    /// <summary>Retry (UI thread, with <see cref="PlaybackStatus.Reset"/>): the next error is reported even if its line is the same.</summary>
    public void Reset() => _reported = null;

    void OnChanged()
    {
        if (_closed) return;
        _queue.TryEnqueue(Render);
    }

    void Render()
    {
        if (_closed) return;
        _screen.SetBufferingLine(_status.ShowBuffering);
        var current = _status.Error;
        if (current is null) _reported = null; // cleared (Retry): the same line can be reported again
        if (current is { } error && error != _reported)
        {
            _reported = error;
            _sourceError(error);
        }
    }
    /// <summary>The buffering line element (collapsed by the caller as needed); the overlay check draws the same one.</summary>
    internal static FrameworkElement BuildBufferingLine()
    {
        var panel = new StackPanel
        {
            Spacing = 8,
            Margin = new Thickness(48),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
        };
        panel.Children.Add(new TextBlock { Text = ScreenModel.BufferingText, FontSize = 18, Foreground = new SolidColorBrush(Colors.White) });
        panel.Children.Add(new ProgressBar
        {
            IsIndeterminate = true,
            Width = 220,
            Height = 2,
            MinHeight = 2,
            HorizontalAlignment = HorizontalAlignment.Left,
            Foreground = new SolidColorBrush(Colors.White),
            Background = new SolidColorBrush(Color.FromArgb(0x40, 255, 255, 255)),
            IsHitTestVisible = false,
        });
        return panel;
    }

    /// <summary>
    /// The line's text (a line from <see cref="BuildBufferingLine"/>): "Buffering…", or the opening line's text, which shows
    /// in the same place and look (<see cref="ScreenState.WaitLine"/>).
    /// </summary>
    internal static void SetLineText(FrameworkElement line, string text)
    {
        if (line is StackPanel panel && panel.Children.Count > 0 && panel.Children[0] is TextBlock label && label.Text != text)
            label.Text = text;
    }
}
