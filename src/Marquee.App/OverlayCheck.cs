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
/// overlay, <see cref="BottomBar"/>, <see cref="NoticeLine"/>, <see cref="IntermissionCard"/>, <see cref="OledView"/>) with
/// sample data. The 13 phases, in order:
/// <list type="number">
/// <item>none;</item>
/// <item>buffering line;</item>
/// <item>subtitle line;</item>
/// <item>bottom bar;</item>
/// <item>bar while scrubbing;</item>
/// <item>notice line;</item>
/// <item>paused: the paused card and the bar;</item>
/// <item>title block (M5): the paused card with an invented title;</item>
/// <item>finished;</item>
/// <item>error;</item>
/// <item>black layer (OLED care): the paused card and the bar under OLED care's black cover, faded in over 2 s to fully
/// opaque and held;</item>
/// <item>near-black layer: the same, woken at once, then faded in to 0.98 (the design's fallback if the opaque cover drops
/// Dolby Vision);</item>
/// <item>shift: the cover lifted, the paused card and the bar shown, and the overlay layer shifted to its ring's corners,
/// (−3,−3), (3,−3), (3,3), (−3,3), one every 2.5 s. Leaving it puts the shift back at 0,0.</item>
/// </list>
/// Playback is paused from the paused phase to the title block, and again from the black layer to the shift; it plays in
/// the others. Each phase is logged and shown in the title (each corner of the shift is logged too). Only created with
/// <c>--overlay-check</c>.
/// </summary>
sealed class OverlayCheck
{
    static readonly TimeSpan PhaseLength = TimeSpan.FromSeconds(10);

    enum Phase
    {
        None, BufferingLine, SubtitleLine, BottomBar, Scrubbing, NoticeLine, Paused, TitleBlock, Finished, Error, BlackLayer,
        NearBlackLayer, Shift,
    }

    static readonly string[] PhaseNames =
    [
        "none", "buffering line", "subtitle line", "bottom bar", "bar while scrubbing", "notice line", "paused", "title block",
        "finished", "error", "black layer", "near-black layer", "shift",
    ];

    // Sample data: 0:42:10 of 1:50:41, scrubbing to 1:02:30.
    static readonly TimeSpan SamplePosition = new(0, 42, 10);
    static readonly TimeSpan SampleTotal = new(1, 50, 41);
    static readonly TimeSpan SampleScrub = new(1, 2, 30);
    static readonly Chip[] SampleChips = [new("4K", false), new("DOLBY VISION", false), new("ATMOS", false), new("EN · CC", true)];
    const string SampleSubtitle = "This is how a subtitle line looks over Dolby Vision.";
    const string SampleNotice = "Audio · English · Dolby Atmos";
    const string SampleError = "Stream stopped responding";
    // OLED care: the near-black fallback's held opacity, and the shift phase's corners (the orbit's ring, ±3 DIP), one per
    // ShiftCornerLength: four corners fill the 10 s phase.
    const double NearBlackOpacity = 0.98;
    static readonly (int X, int Y)[] ShiftCorners = [(-3, -3), (3, -3), (3, 3), (-3, 3)];
    static readonly TimeSpan ShiftCornerLength = TimeSpan.FromSeconds(2.5);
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
    readonly OledView _oled;
    readonly DispatcherQueueTimer _cornerTimer;
    int _phase = -1;
    int _corner;

    /// <param name="root">The window's root: the card's dim goes on it, directly above the picture.</param>
    /// <param name="layer">The overlay layer: the check's views go in it, as the screen's do.</param>
    /// <param name="subtitles">The window's subtitle overlay: in the overlay check it is never wired to the cue router.</param>
    /// <param name="oled">OLED care's applier: the black cover and the overlay shift for the last three phases.</param>
    public OverlayCheck(Window window, Grid root, Grid layer, MediaPlayer player, DispatcherQueue queue, SubtitleOverlay subtitles,
        OledView oled)
    {
        _window = window;
        _player = player;
        _subtitles = subtitles;
        _oled = oled;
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

        _cornerTimer = queue.CreateTimer();
        _cornerTimer.Interval = ShiftCornerLength;
        _cornerTimer.IsRepeating = true;
        _cornerTimer.Tick += (_, _) => NextCorner();
    }

    public void Start()
    {
        if (_phase >= 0) return;
        Advance();
        _timer.Start();
    }

    public void Stop()
    {
        _timer.Stop();
        _cornerTimer.Stop();
    }

    void Advance()
    {
        var wasPaused = _phase >= 0 && IsPausedPhase((Phase)_phase);
        var wasShift = _phase >= 0 && (Phase)_phase == Phase.Shift;
        _phase = (_phase + 1) % PhaseNames.Length;
        var phase = (Phase)_phase;

        // The corner timer first, so no corner lands after the shift is put back.
        if (wasShift)
        {
            _cornerTimer.Stop();
            _oled.SetShift(0, 0);
        }

        _bufferingLine.Visibility = phase == Phase.BufferingLine ? Visibility.Visible : Visibility.Collapsed;
        _subtitles.Show(phase == Phase.SubtitleLine ? SampleSubtitle : null);
        _bar.SetScrubPreview(phase == Phase.Scrubbing ? SampleScrub.TotalSeconds / SampleTotal.TotalSeconds : null,
            phase == Phase.Scrubbing ? CardModel.Elapsed(SampleScrub, SampleTotal) : null);
        _bar.Show(phase is Phase.BottomBar or Phase.Scrubbing || IsPausedPhase(phase));
        _notice.Show(phase == Phase.NoticeLine ? SampleNotice : null, belowCard: false);
        switch (phase)
        {
            // The OLED care phases (11-13) are a paused screen: the paused card, as the real cover fades over it.
            case Phase.Paused or Phase.BlackLayer or Phase.NearBlackLayer or Phase.Shift: _card.ShowPaused(null, SampleChips); break;
            case Phase.TitleBlock: _card.ShowPaused(SampleTitle, SampleChips); break;
            // M6: the fuller Finished card (the Up next line, Play next first); the plain one is the same card without them.
            case Phase.Finished: _card.ShowFinished(CardModel.FinishedLine(SampleTitle), CardModel.UpNextLine(1, 4, "The Ridge")); break;
            case Phase.Error: _card.ShowError(SampleError, RetryButton.Enabled); break;
            default: _card.Hide(); break;
        }

        // The paused and title-block phases run back to back, paused throughout; the three OLED phases (after Error) pause too.
        if (IsPausedPhase(phase)) _player.Pause();
        else if (wasPaused) _player.Play();

        var title = $"Overlay check — phase {_phase + 1}: {PhaseNames[_phase]}";
        _window.Title = title;
        AppLog.Info(title);
        if (wasShift) AppLog.Info($"overlay check: shift {_oled.Shift.X},{_oled.Shift.Y}");

        switch (phase)
        {
            case Phase.BlackLayer: _oled.FadeToBlack(1.0); break;
            case Phase.NearBlackLayer:
                _oled.Wake(); // at once, then the fallback's fade from nothing
                _oled.FadeToBlack(NearBlackOpacity);
                break;
            case Phase.Shift:
                _oled.Wake();
                _corner = -1;
                NextCorner();
                _cornerTimer.Start();
                break;
        }
    }

    /// <summary>The shift phase's next corner (the first on entering it); a tick that lands after the phase does nothing.</summary>
    void NextCorner()
    {
        if (_phase < 0 || (Phase)_phase != Phase.Shift) return;
        _corner = (_corner + 1) % ShiftCorners.Length;
        var (x, y) = ShiftCorners[_corner];
        _oled.SetShift(x, y);
        AppLog.Info($"overlay check: shift {x},{y}");
    }

    /// <summary>Playback is paused in these phases: the paused card's two, and OLED care's three.</summary>
    static bool IsPausedPhase(Phase phase) =>
        phase is Phase.Paused or Phase.TitleBlock or Phase.BlackLayer or Phase.NearBlackLayer or Phase.Shift;
}
