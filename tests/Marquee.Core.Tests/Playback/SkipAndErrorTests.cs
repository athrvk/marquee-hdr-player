using Marquee.Core.Playback;
using Microsoft.Extensions.Time.Testing;

namespace Marquee.Core.Tests.Playback;

public class SkipAndErrorTests
{
    private static readonly TimeSpan Ten = TimeSpan.FromSeconds(10);
    private static TimeSpan S(double s) => TimeSpan.FromSeconds(s);

    private static (SkipCoalescer Skips, FakeTimeProvider Clock, List<string> Log) Create()
    {
        var clock = new FakeTimeProvider();
        var log = new List<string>();
        return (new SkipCoalescer(clock, log.Add), clock, log);
    }

    [Fact]
    public void With_no_seek_in_flight_a_press_builds_on_the_current_position()
    {
        var (skips, _, _) = Create();
        Assert.Equal(S(1810), skips.Press(Ten, S(1800), S(6000)));
        Assert.Null(skips.OnLanded());
        Assert.Equal(S(1795), skips.Press(-Ten, S(1805), S(6000)));
    }

    [Fact]
    public void Presses_during_a_seek_in_flight_only_update_the_queued_target_and_one_seek_follows_the_landing()
    {
        var (skips, _, _) = Create();
        Assert.Equal(S(1810), skips.Press(Ten, S(1800), S(6000)));
        // The player's position is frozen during a stalled seek: the presses build on the targets, not on it.
        Assert.Null(skips.Press(Ten, S(1800), S(6000)));
        Assert.Null(skips.Press(Ten, S(1800), S(6000)));
        Assert.Null(skips.Press(Ten, S(1800), S(6000)));
        Assert.Equal(S(1840), skips.OnLanded()); // the latest cumulative target, now in flight
        Assert.Null(skips.Press(-Ten, S(1800), S(6000))); // builds on 1840
        Assert.Equal(S(1830), skips.OnLanded());
        Assert.Null(skips.OnLanded()); // idle again
        Assert.Equal(S(1840), skips.Press(Ten, S(1830), S(6000)));
    }

    [Fact]
    public void A_held_key_during_a_stalled_seek_queues_one_seek_not_hundreds()
    {
        var (skips, _, _) = Create();
        Assert.Equal(S(110), skips.Press(Ten, S(100), S(600)));
        for (int i = 0; i < 300; i++) Assert.Null(skips.Press(Ten, S(100), S(600)));
        Assert.Equal(S(599.5), skips.OnLanded()); // clamped at the end
        Assert.Null(skips.OnLanded());
    }

    [Fact]
    public void Presses_that_cancel_out_issue_nothing_after_the_landing()
    {
        var (skips, _, _) = Create();
        Assert.Equal(S(110), skips.Press(Ten, S(100), S(6000)));
        Assert.Null(skips.Press(Ten, S(100), S(6000)));
        Assert.Null(skips.Press(-Ten, S(100), S(6000)));
        Assert.Null(skips.OnLanded()); // back at the in-flight target: no second seek
        Assert.Equal(S(120), skips.Press(Ten, S(110), S(6000)));
    }

    [Fact]
    public void Each_step_clamps_to_zero_and_half_a_second_before_the_end()
    {
        var (skips, _, _) = Create();
        Assert.Equal(TimeSpan.Zero, skips.Press(-Ten, S(5), S(60)));
        Assert.Null(skips.Press(-Ten, S(5), S(60)));
        Assert.Null(skips.Press(Ten, S(5), S(60)));
        Assert.Equal(S(10), skips.OnLanded()); // 5 → 0 → 0 → 10, not 5 - 20 + 10
        Assert.Null(skips.OnLanded());

        Assert.Equal(S(59.5), skips.Press(Ten, S(55), S(60)));
        Assert.Null(skips.Press(Ten, S(55), S(60)));
        Assert.Null(skips.OnLanded());
    }

    [Fact]
    public void Nothing_happens_when_the_duration_is_unknown_or_the_press_would_not_move()
    {
        var (skips, _, _) = Create();
        Assert.Null(skips.Press(Ten, S(5), TimeSpan.Zero));
        Assert.Null(skips.Press(-Ten, TimeSpan.Zero, S(60)));
        Assert.Equal(S(15), skips.Press(Ten, S(5), S(60))); // neither left a seek in flight
    }

    [Fact]
    public void A_landing_with_nothing_in_flight_is_ignored()
    {
        var (skips, _, _) = Create();
        Assert.Null(skips.OnLanded()); // e.g. the seek test's own seek
        Assert.Equal(S(15), skips.Press(Ten, S(5), S(60)));
    }

    [Fact]
    public void Release_clears_the_in_flight_and_queued_seeks()
    {
        var (skips, _, log) = Create();
        Assert.Equal(S(110), skips.Press(Ten, S(100), S(6000)));
        Assert.Null(skips.Press(Ten, S(100), S(6000)));
        skips.Release("media failed");
        Assert.Contains(log, l => l.Contains("media failed", StringComparison.Ordinal));
        Assert.Null(skips.OnLanded()); // the queued 120 is dropped
        Assert.Equal(S(110), skips.Press(Ten, S(100), S(6000))); // ← / → work again
    }

    [Fact]
    public void With_no_landing_within_100s_the_in_flight_state_is_cleared_and_logged()
    {
        var (skips, clock, log) = Create();
        Assert.Equal(S(110), skips.Press(Ten, S(100), S(6000)));
        clock.Advance(S(99.9)); // a real stall can last ~98 s before the source gives up
        Assert.Null(skips.Press(Ten, S(100), S(6000))); // still in flight: queued
        Assert.Empty(log);
        clock.Advance(S(0.2));
        Assert.Equal(S(110), skips.Press(Ten, S(100), S(6000))); // expired: the queued one is dropped, this builds on the position
        Assert.Contains(log, l => l.Contains("no landing", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(null, "Stream stopped responding")]
    [InlineData("gave up after 90 s: Connection refused (10.0.0.5:8080)", "Stream stopped responding")]
    [InlineData("stalled for 8 s", "Stream stopped responding")]
    [InlineData("HTTP 503", "Server returned an error (HTTP 503)")]
    [InlineData("gave up after 90 s: HTTP 502", "Server returned an error (HTTP 502)")]
    [InlineData("HTTP 416", "Server returned an error (HTTP 416)")]
    [InlineData("server does not support seeking", "Server doesn't support seeking")]
    [InlineData("InvalidDataException: bad box at host:80", "Playback stopped unexpectedly")]
    [InlineData("something odd", "Playback stopped unexpectedly")]
    [InlineData("InvalidOperationException: the decoder is not installed", "Playback stopped unexpectedly")]
    [InlineData("Install the codec pack", "Playback stopped unexpectedly")]
    [InlineData("Stall: no bytes", "Stream stopped responding")]
    public void Detail_maps_to_a_friendly_line(string? detail, string expected)
    {
        Assert.Equal(expected, ErrorMessages.From(detail));
    }

    // An audio switch: Media Foundation runs 2 (sometimes 3) seeks of its own, and each one lands (SeekLanded).

    [Fact]
    public void The_landings_of_an_audio_switch_are_not_the_landing_of_a_skip_in_flight()
    {
        var (skips, _, _) = Create();
        Assert.Equal(S(110), skips.Press(Ten, S(100), S(6000)));
        skips.BeginAudioSwitch();
        Assert.True(skips.AudioSwitchInFlight);
        Assert.Null(skips.Press(Ten, S(110), S(6000))); // queued: builds on the in-flight 110
        Assert.Null(skips.OnLanded());
        Assert.Null(skips.OnLanded());
        Assert.Null(skips.OnLanded());
        Assert.Equal(S(110), skips.InFlight); // none of them counted
        Assert.Equal(S(120), skips.Queued);

        Assert.Equal(S(120), skips.EndAudioSwitch()); // the switch is in effect: the queued skip is set now
        Assert.False(skips.AudioSwitchInFlight);
        Assert.Equal(S(120), skips.InFlight);
        Assert.Null(skips.OnLanded());
        Assert.Equal(S(130), skips.Press(Ten, S(120), S(6000))); // idle again
    }

    [Fact]
    public void A_skip_pressed_during_an_audio_switch_is_queued_and_set_once_the_switch_is_in_effect()
    {
        var (skips, _, _) = Create();
        skips.BeginAudioSwitch();
        Assert.Null(skips.Press(Ten, S(100), S(6000))); // nothing in flight, but the switch's seeks are: queued on the position
        Assert.Null(skips.Press(Ten, S(100), S(6000)));
        Assert.Null(skips.InFlight);
        Assert.Equal(S(120), skips.Queued);
        Assert.Null(skips.OnLanded());

        Assert.Equal(S(120), skips.EndAudioSwitch());
        Assert.Equal(S(120), skips.InFlight);
        Assert.Null(skips.OnLanded());
        Assert.Null(skips.InFlight);
    }

    [Fact]
    public void An_audio_switch_with_no_skip_leaves_the_skips_idle()
    {
        var (skips, _, _) = Create();
        skips.BeginAudioSwitch();
        Assert.Null(skips.Press(Ten, S(100), S(6000)));
        Assert.Null(skips.Press(-Ten, S(100), S(6000))); // cancelled out: back at the position
        Assert.Null(skips.Queued);
        Assert.Null(skips.EndAudioSwitch());
        Assert.Null(skips.EndAudioSwitch()); // a second end (e.g. a late event) changes nothing
        Assert.Equal(S(110), skips.Press(Ten, S(100), S(6000)));
    }

    [Fact]
    public void Release_ends_an_audio_switch_too()
    {
        var (skips, _, log) = Create();
        skips.BeginAudioSwitch();
        Assert.Null(skips.Press(Ten, S(100), S(6000)));
        skips.Release("media failed");
        Assert.False(skips.AudioSwitchInFlight);
        Assert.Contains(log, l => l.Contains("media failed", StringComparison.Ordinal));
        Assert.Null(skips.Queued);
        Assert.Equal(S(110), skips.Press(Ten, S(100), S(6000))); // ← / → work again
    }

    [Fact]
    public void An_audio_switch_not_in_effect_within_100s_is_dropped_at_the_next_press()
    {
        var (skips, clock, log) = Create();
        skips.BeginAudioSwitch();
        clock.Advance(S(99.9));
        Assert.True(skips.AudioSwitchInFlight);
        Assert.Null(skips.Press(Ten, S(100), S(6000)));
        clock.Advance(S(0.2));
        Assert.False(skips.AudioSwitchInFlight);
        Assert.Equal(S(110), skips.Press(Ten, S(100), S(6000))); // expired: the queued one is dropped
        Assert.Contains(log, l => l.Contains("audio switch", StringComparison.Ordinal));
        Assert.Null(skips.EndAudioSwitch()); // the late event does not take the skip in flight
        Assert.Equal(S(110), skips.InFlight);
    }

    // A pick while paused: Media Foundation holds the switch until Play, so the hold's clock waits for Play too.

    [Fact]
    public void A_switch_picked_while_paused_does_not_time_out_before_play()
    {
        var (skips, clock, log) = Create();
        skips.BeginAudioSwitch(waitsForPlay: true);
        clock.Advance(S(150)); // paused for longer than the timeout
        Assert.True(skips.AudioSwitchInFlight);
        Assert.Null(skips.Press(Ten, S(100), S(6000))); // still queued, not set while paused
        Assert.Equal(S(110), skips.Queued);
        Assert.Null(skips.OnLanded()); // Starting #1 of the switch (it runs at Play) is not the skip's landing
        Assert.Empty(log);

        skips.OnPlaying();
        Assert.Equal(S(110), skips.EndAudioSwitch()); // the switch is in effect: the queued skip is set now
    }

    [Fact]
    public void Once_playing_a_switch_picked_while_paused_times_out_100s_later()
    {
        var (skips, clock, log) = Create();
        var ended = 0;
        skips.AudioSwitchEnded += () => ended++;
        skips.BeginAudioSwitch(waitsForPlay: true);
        clock.Advance(S(150));
        skips.OnPlaying();
        clock.Advance(S(99.9));
        Assert.True(skips.AudioSwitchInFlight);
        Assert.Null(skips.Press(Ten, S(100), S(6000)));
        clock.Advance(S(0.2));
        Assert.False(skips.AudioSwitchInFlight);
        Assert.Equal(1, ended);
        Assert.Contains(log, l => l.Contains("audio switch", StringComparison.Ordinal));
        Assert.Equal(S(110), skips.Press(Ten, S(100), S(6000))); // ← / → work again; the queued one was dropped
    }

    [Fact]
    public void Playing_again_does_not_extend_a_switch_whose_clock_is_running()
    {
        var (skips, clock, _) = Create();
        skips.BeginAudioSwitch();
        clock.Advance(S(60));
        skips.OnPlaying(); // e.g. buffering ended
        clock.Advance(S(40.1));
        Assert.False(skips.AudioSwitchInFlight);
    }

    [Fact]
    public void A_landing_after_the_switch_timed_out_ends_the_hold_like_a_press_does()
    {
        var (skips, clock, log) = Create();
        var ended = 0;
        skips.AudioSwitchEnded += () => ended++;
        skips.BeginAudioSwitch();
        Assert.Null(skips.Press(Ten, S(100), S(6000)));
        clock.Advance(S(100.1));
        Assert.Null(skips.OnLanded()); // the same expiry rule as the getter and Press: the hold ends, nothing is queued
        Assert.Equal(1, ended);
        Assert.Null(skips.Queued);
        Assert.Contains(log, l => l.Contains("audio switch", StringComparison.Ordinal));
        Assert.Equal(S(110), skips.Press(Ten, S(100), S(6000)));
    }

    [Fact]
    public void Release_raises_audio_switch_ended_only_when_a_switch_was_held()
    {
        var (skips, _, _) = Create();
        var ended = 0;
        skips.AudioSwitchEnded += () => ended++;
        Assert.Equal(S(110), skips.Press(Ten, S(100), S(6000)));
        skips.Release("no switch");
        Assert.Equal(0, ended);
        skips.BeginAudioSwitch();
        skips.Release("media failed");
        Assert.Equal(1, ended);
        skips.BeginAudioSwitch();
        Assert.Null(skips.EndAudioSwitch()); // AudioSwitched: the app refreshes on that event itself
        Assert.Equal(1, ended);
    }
}
