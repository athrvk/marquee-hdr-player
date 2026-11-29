using Marquee.Core.Playback;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Marquee.App;

/// <summary>
/// Shows <see cref="PlaybackStatus"/> over the video: the buffering line ("Buffering…" plus a thin indeterminate bar,
/// top-left, plain white, no dim, not hit-testable: the shape the overlay check proved safe for Dolby Vision) and the
/// one-line error, through the window's error text. <see cref="PlaybackStatus.Changed"/> arrives on any thread; this
/// marshals to the UI thread.
/// </summary>
sealed class StatusOverlay
{
    readonly PlaybackStatus _status;
    readonly DispatcherQueue _queue;
    readonly Action<string> _showError;
    readonly FrameworkElement _bufferingLine;
    bool _closed;

    public StatusOverlay(Grid root, PlaybackStatus status, DispatcherQueue queue, Action<string> showError)
    {
        _status = status;
        _queue = queue;
        _showError = showError;
        _bufferingLine = BuildBufferingLine();
        _bufferingLine.Visibility = Visibility.Collapsed;
        root.Children.Add(_bufferingLine);
        status.Changed += OnChanged;
    }

    public void Close()
    {
        _closed = true;
        _status.Changed -= OnChanged;
    }

    void OnChanged()
    {
        if (_closed) return;
        _queue.TryEnqueue(Render);
    }

    void Render()
    {
        if (_closed) return;
        var error = _status.Error;
        _bufferingLine.Visibility = _status.ShowBuffering && error is null ? Visibility.Visible : Visibility.Collapsed;
        if (error is not null) _showError(error);
    }

    static FrameworkElement BuildBufferingLine()
    {
        var panel = new StackPanel
        {
            Spacing = 8,
            Margin = new Thickness(48),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
        };
        panel.Children.Add(new TextBlock { Text = "Buffering…", FontSize = 18, Foreground = new SolidColorBrush(Colors.White) });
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
}
