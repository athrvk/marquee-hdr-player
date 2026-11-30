using Marquee.Core.Playback;
using Microsoft.Extensions.Time.Testing;

namespace Marquee.Core.Tests.Playback;

/// <summary>
/// Scrubs (M4 Task 10): an absolute target from the bar's line (or Watch again) through the same coalescer as ← / →. Pure:
/// no media clips, and the clock never moves.
/// </summary>
public class SkipCoalescerScrubTests
{
    private static readonly TimeSpan Ten = TimeSpan.FromSeconds(10);
    private static TimeSpan S(double s) => TimeSpan.FromSeconds(s);

    private static SkipCoalescer Create() => new(new FakeTimeProvider());

    [Fact]
    public void Scrub_with_unknown_duration_does_nothing()
    {
        var skips = Create();
        Assert.Equal(ScrubAction.None, skips.Scrub(S(30), TimeSpan.Zero));
        Assert.Equal(ScrubAction.None, skips.Scrub(S(30), S(-1)));
        Assert.Null(skips.InFlight);
        Assert.Null(skips.Queued);

        // Nor during a seek in flight: the queued skip is left alone.
        Assert.Equal(S(110), skips.Press(Ten, S(100), S(600)));
        Assert.Null(skips.Press(Ten, S(100), S(600)));
        Assert.Equal(ScrubAction.None, skips.Scrub(S(30), TimeSpan.Zero));
        Assert.Equal(S(110), skips.InFlight);
        Assert.Equal(S(120), skips.Queued);
    }

    [Fact]
    public void Scrub_while_idle_sets_now()
    {
        var skips = Create();
        Assert.Equal(ScrubAction.SetNow, skips.Scrub(S(300), S(600)));
        Assert.Equal(S(300), skips.InFlight); // now in flight
        Assert.Null(skips.Queued);
        Assert.Null(skips.OnLanded(S(300)));
        Assert.Null(skips.InFlight); // idle again

        // Clamped like a press: to 0 and half a second before the end.
        Assert.Equal(ScrubAction.SetNow, skips.Scrub(S(-5), S(600)));
        Assert.Equal(TimeSpan.Zero, skips.InFlight);
        Assert.Null(skips.OnLanded(TimeSpan.Zero));
        Assert.Equal(ScrubAction.SetNow, skips.Scrub(S(900), S(600)));
        Assert.Equal(S(599.5), skips.InFlight);
    }

    [Fact]
    public void Scrub_during_a_seek_asks_to_retarget_and_replaces_a_queued_skip()
    {
        var skips = Create();
        Assert.Equal(S(110), skips.Press(Ten, S(100), S(600)));
        Assert.Null(skips.Press(Ten, S(100), S(600))); // queued skip: 120
        Assert.Equal(ScrubAction.TryRetarget, skips.Scrub(S(400), S(600)));
        Assert.Equal(S(110), skips.InFlight); // the seek in flight is the engine's to move
        Assert.Equal(S(400), skips.Queued); // the absolute target replaced the skip

        // The retarget was refused (the start was already taken): the landing of 110 issues the scrub's target.
        Assert.Equal(S(400), skips.OnLanded(S(110)));
        Assert.Equal(S(400), skips.InFlight);
        Assert.Null(skips.Queued);

        // A later press builds on the scrub's target, not on the skip it replaced.
        Assert.Null(skips.Press(Ten, S(110), S(600)));
        Assert.Equal(S(410), skips.Queued);
    }

    [Fact]
    public void Scrub_to_the_target_already_in_flight_issues_nothing_more()
    {
        var skips = Create();
        Assert.Equal(ScrubAction.SetNow, skips.Scrub(S(300), S(600)));
        Assert.Null(skips.Press(Ten, S(100), S(600))); // queued skip: 310
        // e.g. the second click of a double-click on the line, while the first click's seek is still in flight.
        Assert.Equal(ScrubAction.None, skips.Scrub(S(300), S(600)));
        Assert.Equal(S(300), skips.InFlight);
        Assert.Null(skips.Queued); // the absolute target replaced the skip
        Assert.Null(skips.OnLanded(S(300)));
        Assert.Null(skips.InFlight);
    }

    [Fact]
    public void Scrub_during_an_audio_switch_queues()
    {
        var skips = Create();
        Assert.Equal(S(110), skips.Press(Ten, S(100), S(600)));
        skips.BeginAudioSwitch();
        Assert.Null(skips.Press(Ten, S(110), S(600))); // queued skip: 120
        Assert.Equal(ScrubAction.Queued, skips.Scrub(S(400), S(600)));
        Assert.Equal(S(400), skips.Queued); // replaces the queued skip
        Assert.Equal(S(110), skips.InFlight);
        Assert.Null(skips.OnLanded(S(400))); // the switch's own landings are ignored, even one on the same position
        Assert.Equal(S(400), skips.Queued);

        Assert.Equal(S(400), skips.EndAudioSwitch()); // the switch is in effect: the scrub is set now
        Assert.Equal(S(400), skips.InFlight);
        Assert.Null(skips.Queued);

        // With nothing in flight, the switch holds a scrub too (Watch again while a paused switch waits for Play).
        Assert.Null(skips.OnLanded(S(400)));
        skips.BeginAudioSwitch(waitsForPlay: true);
        Assert.Equal(ScrubAction.Queued, skips.Scrub(TimeSpan.Zero, S(600)));
        Assert.Null(skips.InFlight);
        Assert.Equal(TimeSpan.Zero, skips.Queued);
        Assert.Equal(TimeSpan.Zero, skips.EndAudioSwitch());
    }

    [Fact]
    public void A_landing_on_the_queued_target_does_not_issue_it_again()
    {
        // The engine took the retarget, and the retargeted seek landed before the window called OnRetargeted.
        var skips = Create();
        Assert.Equal(ScrubAction.SetNow, skips.Scrub(S(300), S(600)));
        Assert.Equal(ScrubAction.TryRetarget, skips.Scrub(S(40), S(600)));
        Assert.Null(skips.OnLanded(S(40))); // the queued 40 is what just landed: dropped, not re-issued
        Assert.Null(skips.InFlight);
        Assert.Null(skips.Queued);

        skips.OnRetargeted(S(40)); // late: changes nothing
        Assert.Null(skips.InFlight);
        Assert.Null(skips.Queued);
        Assert.Equal(S(110), skips.Press(Ten, S(100), S(600))); // idle: ← / → set at once
    }

    [Fact]
    public void Retargeted_scrub_becomes_the_seek_in_flight()
    {
        var skips = Create();
        Assert.Equal(S(110), skips.Press(Ten, S(100), S(600)));
        Assert.Equal(ScrubAction.TryRetarget, skips.Scrub(S(40), S(600)));
        skips.OnRetargeted(S(40));
        Assert.Equal(S(40), skips.InFlight);
        Assert.Null(skips.Queued);

        // A second scrub during the same (still stalled) seek: retargeted again.
        Assert.Equal(ScrubAction.TryRetarget, skips.Scrub(S(70), S(600)));
        skips.OnRetargeted(S(30)); // not the queued target (a stale call): changes nothing
        Assert.Equal(S(40), skips.InFlight);
        Assert.Equal(S(70), skips.Queued);
        skips.OnRetargeted(S(70));
        Assert.Equal(S(70), skips.InFlight);
        Assert.Null(skips.Queued);

        Assert.Null(skips.OnLanded(S(70))); // one landing, on the newest target
        Assert.Null(skips.InFlight);
    }
}
