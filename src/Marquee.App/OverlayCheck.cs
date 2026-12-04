using Marquee.Core.Identity;
using Marquee.Core.Screen;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Media.Playback;

namespace Marquee.App;

/// <summary>
/// Risk check for the screen's overlays: cycles each overlay kind over the playing video, 10 s per phase, so the owner can
/// watch whether the monitor leaves Dolby Vision mode. Every phase draws the real view (the buffering line, the subtitle
/// overlay, <see cref="BottomBar"/>, <see cref="NoticeLine"/>, <see cref="IntermissionCard"/>) with sample data; the title-block
/// phase (M5) is the paused card with an invented title. Playback is paused during the paused and title-block phases only. Each phase is logged and shown in the title. Only created with <c>--overlay-check</c>.
/// </summary>
sealed class OverlayCheck
{
    static readonly TimeSpan PhaseLength = TimeSpan.FromSeconds(10);

    enum Phase { None, BufferingLine, SubtitleLine, BottomBar, Scrubbing, NoticeLine, Paused, TitleBlock, Finished, Error }

    static readonly string[] PhaseNames =
    [
        "none", "buffering line", "subtitle line", "bottom bar", "bar while scrubbing", "notice line", "paused", "title block",
        "finished", "error",
    ];

    // Sample data: 0:42:10 of 1:50:41, scrubbing to 1:02:30.
    static readonly TimeSpan SamplePosition = new(0, 42, 10);
    static readonly TimeSpan SampleTotal = new(1, 50, 41);
    static readonly TimeSpan SampleScrub = new(1, 2, 30);
    static readonly Chip[] SampleChips = [new("4K", false), new("DOLBY VISION", false), new("ATMOS", false), new("EN · CC", true)];
    const string SampleSubtitle = "This is how a subtitle line looks over Dolby Vision.";
    const string SampleNotice = "Audio · English · Dolby Atmos";
    const string SampleError = "Stream stopped responding";
    // An invented title (M5): the paused card's title block at its fullest (title, episode line, a synopsis that wraps).
    static readonly TitleInfo SampleTitle = new("Northbound", null, 1, new[] { 3 }, "The Pass",
        "A storm closes the mountain road and the crew has until dawn to reach the border.");

    readonly Window _window;
    readonly MediaPlayer _player;
    readonly DispatcherQueueTimer _timer;
    readonly FrameworkElement _bufferingLine;
    readonly SubtitleOverlay _subtitles;
    readonly BottomBar _bar;
    readonly NoticeLine _notice;
    readonly IntermissionCard _card;
    int _phase = -1;

    /// <param name="root">The window's root: the card's dim goes on it, directly above the picture.</param>
    /// <param name="layer">The overlay layer: the check's views go in it, as the screen's do.</param>
    /// <param name="subtitles">The window's subtitle overlay: in the overlay check it is never wired to the cue router.</param>
    public OverlayCheck(Window window, Grid root, Grid layer, MediaPlayer player, DispatcherQueue queue, SubtitleOverlay subtitles)
    {
        _window = window;
        _player = player;
        _subtitles = subtitles;
        _card = new IntermissionCard(root, layer); // its dim goes on the root, directly above the picture
        _bufferingLine = StatusOverlay.BuildBufferingLine();
        _bufferingLine.Visibility = Visibility.Collapsed;
        layer.Children.Add(_bufferingLine);
        _notice = new NoticeLine(layer);
        _bar = new BottomBar(layer);

        double total = SampleTotal.TotalSeconds;
        _bar.SetTimes(CardModel.Elapsed(SamplePosition, SampleTotal), CardModel.Remaining(SamplePosition, SampleTotal),
            SamplePosition.TotalSeconds / total);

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
        var wasPaused = _phase >= 0 && IsPausedPhase((Phase)_phase);
        _phase = (_phase + 1) % PhaseNames.Length;
        var phase = (Phase)_phase;

        _bufferingLine.Visibility = phase == Phase.BufferingLine ? Visibility.Visible : Visibility.Collapsed;
        _subtitles.Show(phase == Phase.SubtitleLine ? SampleSubtitle : null);
        _bar.SetScrubPreview(phase == Phase.Scrubbing ? SampleScrub.TotalSeconds / SampleTotal.TotalSeconds : null,
            phase == Phase.Scrubbing ? CardModel.Elapsed(SampleScrub, SampleTotal) : null);
        _bar.Show(phase is Phase.BottomBar or Phase.Scrubbing || IsPausedPhase(phase));
        _notice.Show(phase == Phase.NoticeLine ? SampleNotice : null, belowCard: false);
        switch (phase)
        {
            case Phase.Paused: _card.ShowPaused(null, SampleChips); break;
            case Phase.TitleBlock: _card.ShowPaused(SampleTitle, SampleChips); break;
            // M6: the fuller Finished card (the Up next line, Play next first); the plain one is the same card without them.
            case Phase.Finished: _card.ShowFinished(CardModel.FinishedLine(SampleTitle), CardModel.UpNextLine(1, 4, "The Ridge")); break;
            case Phase.Error: _card.ShowError(SampleError, RetryButton.Enabled); break;
            default: _card.Hide(); break;
        }

        // The paused and title-block phases run back to back, paused throughout.
        if (IsPausedPhase(phase)) _player.Pause();
        else if (wasPaused) _player.Play();

        var title = $"Overlay check — phase {_phase + 1}: {PhaseNames[_phase]}";
        _window.Title = title;
        AppLog.Info(title);
    }

    static bool IsPausedPhase(Phase phase) => phase is Phase.Paused or Phase.TitleBlock;
}
