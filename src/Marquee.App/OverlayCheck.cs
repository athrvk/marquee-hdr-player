using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Media.Playback;
using Windows.UI;
using Windows.UI.Text;
using FontWeights = Microsoft.UI.Text.FontWeights;

namespace Marquee.App;

/// <summary>
/// Risk check for the "intermission" UI: cycles each overlay kind over the playing video, 10 s per phase, so the owner can
/// watch whether the monitor leaves Dolby Vision mode. Only created with <c>--overlay-check</c>.
/// </summary>
sealed class OverlayCheck
{
    static readonly TimeSpan PhaseLength = TimeSpan.FromSeconds(10);
    static readonly string[] PhaseNames = ["none", "hairline", "buffering line", "subtitle line", "paused card"];

    readonly Window _window;
    readonly MediaPlayer _player;
    readonly DispatcherQueueTimer _timer;
    readonly FrameworkElement[] _phaseElements;
    int _phase = -1;

    public OverlayCheck(Window window, Grid root, MediaPlayer player, DispatcherQueue queue)
    {
        _window = window;
        _player = player;
        _phaseElements = [BuildHairline(), BuildBufferingLine(), BuildSubtitle(), BuildPausedCard()];
        foreach (var element in _phaseElements)
        {
            element.Visibility = Visibility.Collapsed;
            root.Children.Add(element);
        }

        _timer = queue.CreateTimer();
        _timer.Interval = PhaseLength;
        _timer.IsRepeating = true;
        _timer.Tick += (_, _) => Advance();
    }

    public void Start()
    {
        if (_phase >= 0) return;
        Advance();
        _timer.Start();
    }

    public void Stop() => _timer.Stop();

    void Advance()
    {
        var wasPaused = _phase == 4;
        _phase = (_phase + 1) % PhaseNames.Length;
        for (var i = 0; i < _phaseElements.Length; i++)
            _phaseElements[i].Visibility = i == _phase - 1 ? Visibility.Visible : Visibility.Collapsed;

        if (_phase == 4) _player.Pause();
        else if (wasPaused) _player.Play();

        var title = $"Overlay check — phase {_phase + 1}: {PhaseNames[_phase]}";
        _window.Title = title;
        AppLog.Info(title);
    }

    static Brush White => new SolidColorBrush(Colors.White);
    static Brush Black(byte alpha) => new SolidColorBrush(Color.FromArgb(alpha, 0, 0, 0));

    static TextBlock Text(string text, double size, FontWeight? weight = null, double opacity = 1) => new()
    {
        Text = text,
        FontSize = size,
        FontWeight = weight ?? FontWeights.Normal,
        Foreground = White,
        Opacity = opacity,
    };

    // 2 px line on the bottom edge, about 38% filled.
    static FrameworkElement BuildHairline()
    {
        var line = new Grid { Height = 2, VerticalAlignment = VerticalAlignment.Bottom, Background = new SolidColorBrush(Color.FromArgb(0x40, 255, 255, 255)) };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38, GridUnitType.Star) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(62, GridUnitType.Star) });
        line.Children.Add(new Border { Background = White });
        return line;
    }

    // "Buffering…" plus a thin bar, top-left.
    static FrameworkElement BuildBufferingLine()
    {
        var panel = new StackPanel { Spacing = 8, Margin = new Thickness(48), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        panel.Children.Add(Text("Buffering…", 18));
        var bar = new Grid { Width = 220, Height = 2, HorizontalAlignment = HorizontalAlignment.Left, Background = new SolidColorBrush(Color.FromArgb(0x40, 255, 255, 255)) };
        bar.Children.Add(new Border { Width = 80, HorizontalAlignment = HorizontalAlignment.Left, Background = White });
        panel.Children.Add(bar);
        return panel;
    }

    // White text, bottom-centre.
    static FrameworkElement BuildSubtitle() => new TextBlock
    {
        Text = "This is how a subtitle line looks over Dolby Vision.",
        FontSize = 32,
        Foreground = White,
        TextAlignment = TextAlignment.Center,
        TextWrapping = TextWrapping.Wrap,
        MaxWidth = 1400,
        Margin = new Thickness(0, 0, 0, 90),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Bottom,
    };

    // Black layer at 45% over the frame, plus the card text top-left.
    static FrameworkElement BuildPausedCard()
    {
        var card = new Grid();
        card.Children.Add(new Border { Background = Black(0x73) }); // 45% of 255

        var panel = new StackPanel { Spacing = 10, Margin = new Thickness(72, 64, 72, 0), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        panel.Children.Add(Text("PAUSED · 0:42:10 of 1:50:41", 14, FontWeights.SemiBold, 0.8));
        panel.Children.Add(Text("Northbound", 56, FontWeights.SemiBold));
        panel.Children.Add(Text("S1 · E3 “The Pass”", 22));
        panel.Children.Add(new TextBlock
        {
            Text = "A storm closes the mountain road and the crew has until dawn to reach the border.",
            FontSize = 18,
            Foreground = White,
            Opacity = 0.85,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 720,
        });

        var chips = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 6, 0, 0) };
        foreach (var chip in new[] { "DOLBY VISION", "ATMOS", "EN · CC" })
        {
            chips.Children.Add(new Border
            {
                BorderBrush = White,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(10, 4, 10, 4),
                Child = Text(chip, 13, FontWeights.SemiBold),
            });
        }
        panel.Children.Add(chips);
        card.Children.Add(panel);
        return card;
    }
}
