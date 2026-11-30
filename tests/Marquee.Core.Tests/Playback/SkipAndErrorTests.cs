using Marquee.Core.IO;
using Marquee.Core.Playback;
using Marquee.Core.Video;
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
        Assert.Null(skips.OnLanded(S(1810)));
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
        Assert.Equal(S(1840), skips.OnLanded(S(1810))); // the latest cumulative target, now in flight
        Assert.Null(skips.Press(-Ten, S(1800), S(6000))); // builds on 1840
        Assert.Equal(S(1830), skips.OnLanded(S(1840)));
        Assert.Null(skips.OnLanded(S(1830))); // idle again
        Assert.Equal(S(1840), skips.Press(Ten, S(1830), S(6000)));
    }

    [Fact]
    public void A_held_key_during_a_stalled_seek_queues_one_seek_not_hundreds()
    {
        var (skips, _, _) = Create();
        Assert.Equal(S(110), skips.Press(Ten, S(100), S(600)));
        for (int i = 0; i < 300; i++) Assert.Null(skips.Press(Ten, S(100), S(600)));
        Assert.Equal(S(599.5), skips.OnLanded(S(110))); // clamped at the end
        Assert.Null(skips.OnLanded(S(599.5)));
    }

    [Fact]
    public void Presses_that_cancel_out_issue_nothing_after_the_landing()
    {
        var (skips, _, _) = Create();
        Assert.Equal(S(110), skips.Press(Ten, S(100), S(6000)));
        Assert.Null(skips.Press(Ten, S(100), S(6000)));
        Assert.Null(skips.Press(-Ten, S(100), S(6000)));
        Assert.Null(skips.OnLanded(S(110))); // back at the in-flight target: no second seek
        Assert.Equal(S(120), skips.Press(Ten, S(110), S(6000)));
    }

    [Fact]
    public void Each_step_clamps_to_zero_and_half_a_second_before_the_end()
    {
        var (skips, _, _) = Create();
        Assert.Equal(TimeSpan.Zero, skips.Press(-Ten, S(5), S(60)));
        Assert.Null(skips.Press(-Ten, S(5), S(60)));
        Assert.Null(skips.Press(Ten, S(5), S(60)));
        Assert.Equal(S(10), skips.OnLanded(TimeSpan.Zero)); // 5 → 0 → 0 → 10, not 5 - 20 + 10
        Assert.Null(skips.OnLanded(S(10)));

        Assert.Equal(S(59.5), skips.Press(Ten, S(55), S(60)));
        Assert.Null(skips.Press(Ten, S(55), S(60)));
        Assert.Null(skips.OnLanded(S(59.5)));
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
        Assert.Null(skips.OnLanded(S(30))); // e.g. the seek test's own seek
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
        Assert.Null(skips.OnLanded(S(110))); // the queued 120 is dropped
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

    public static TheoryData<Exception, string> OpenFailures => new()
    {
        { new UnsupportedMediaException("Video codec 'vp9' isn't supported."), "Video codec 'vp9' isn't supported." },
        { new SourceFailedException("gave up after 90 s: HTTP 503"), "Server returned an error (HTTP 503)" },
        { new SourceFailedException("gave up after 90 s: Connection refused (10.0.0.5:8080)"), ErrorMessages.Stalled },
        { new SourceFailedException("server does not support seeking"), ErrorMessages.NoSeeking },
        { new InvalidDataException("bad EBML header"), ErrorMessages.Unexpected },
        { new InvalidOperationException("InvalidOperationException: the demuxer failed"), ErrorMessages.Unexpected },
        { new HttpRequestException("No such host is known. (example.test:80)"), ErrorMessages.Unexpected },
        { new IOException("SocketException: Connection reset"), ErrorMessages.Unexpected },
    };

    [Theory]
    [MemberData(nameof(OpenFailures))]
    public void ForOpen_never_shows_a_type_name(Exception ex, string expected)
    {
        var line = ErrorMessages.ForOpen(ex);
        Assert.Equal(expected, line);
        Assert.DoesNotContain(ex.GetType().Name, line, StringComparison.Ordinal);
        Assert.DoesNotContain("Exception", line, StringComparison.Ordinal);
    }

    // ---- Where Retry starts (design "Error card and Retry"): the queued skip, else the seek in flight, else the position,
    // as of when the error was first raised. ----

    [Fact]
    public void Retry_starts_at_the_queued_skip_else_the_seek_in_flight_else_the_position()
    {
        static TimeSpan? StartFor(TimeSpan? queued, TimeSpan? inFlight, TimeSpan position)
        {
            var point = new RetryPoint();
            point.Capture(point.Epoch, queued, inFlight, position);
            return point.Take();
        }

        Assert.Equal(S(120), StartFor(S(120), S(110), S(100)));
        Assert.Equal(S(110), StartFor(null, S(110), S(100)));
        Assert.Equal(S(100), StartFor(null, null, S(100)));
    }

    [Fact]
    public void Retry_keeps_the_start_of_the_first_error_and_a_take_clears_it()
    {
        // A source error and Media Foundation's failure both come for one failure: the first one's start is the one.
        var point = new RetryPoint();
        Assert.Null(point.Take()); // nothing failed: no start (Retry after a failed open starts at 0)
        Assert.True(point.Capture(point.Epoch, null, null, S(100)));
        Assert.False(point.Capture(point.Epoch, null, null, S(250)));
        Assert.Equal(S(100), point.Take());
        Assert.Null(point.Take());
        point.StartLanded(); // the Retry's start seek landed
        Assert.True(point.Capture(point.Epoch, null, null, S(300))); // the next failure captures afresh
        Assert.Equal(S(300), point.Take());
    }

    [Fact]
    public void A_retry_that_fails_before_its_start_lands_keeps_the_original_start()
    {
        // The Stremio case: the stream is gone, so the Retry fails again at once. Its start must survive for the next Retry.
        var point = new RetryPoint();
        point.Capture(point.Epoch, null, null, S(1800));
        Assert.Equal(S(1800), point.Take());

        point.Capture(point.Epoch, null, null, TimeSpan.Zero); // the reopen failed (no player position)
        Assert.Equal(S(1800), point.Take());

        point.Capture(point.Epoch, null, null, S(0.5)); // reopened, but the start seek stalled and gave up: the position doesn't show it
        Assert.Equal(S(1800), point.Take());

        point.StartLanded();
        point.Capture(point.Epoch, null, null, S(1830)); // a later failure, after the start landed
        Assert.Equal(S(1830), point.Take());
    }

    [Fact]
    public void A_skip_after_a_retry_beats_its_pending_start()
    {
        var point = new RetryPoint();
        point.Capture(point.Epoch, null, null, S(1800));
        Assert.Equal(S(1800), point.Take());
        point.Capture(point.Epoch, null, S(1810), S(0));
        Assert.Equal(S(1810), point.Take());
    }

    [Fact]
    public void A_retry_from_0_after_a_failed_first_open_leaves_no_start_pending()
    {
        // The first open fails (captures 0); the Retry is that first open and plays from 0 with no start seek, so nothing
        // ever lands. Forty minutes later the stream gives up: the next Retry starts there, not at 0.
        var point = new RetryPoint();
        point.Capture(point.Epoch, null, null, TimeSpan.Zero); // the open failed
        Assert.Equal(TimeSpan.Zero, point.Take());
        int epoch = point.Epoch; // the new pipeline's
        Assert.True(point.Capture(epoch, null, null, S(2400)));
        Assert.Equal(S(2400), point.Take());
    }

    [Fact]
    public void A_capture_from_the_replaced_pipeline_after_the_take_is_ignored()
    {
        // Playback fails at 30:00; Retry takes it. The old source's late Ended (or the old item's MediaFailed) comes after the
        // take, tagged with the old pipeline's epoch: it must not stand in for the new pipeline's first real failure.
        var point = new RetryPoint();
        int old = point.Epoch;
        Assert.True(point.Capture(old, null, null, S(1800)));
        Assert.Equal(S(1800), point.Take());

        Assert.False(point.Capture(old, null, null, S(5))); // stale: ignored
        int current = point.Epoch;
        Assert.NotEqual(old, current);
        point.StartLanded(); // the Retry's start seek landed
        Assert.True(point.Capture(current, null, null, S(2700))); // the new pipeline's real failure
        Assert.Equal(S(2700), point.Take());
    }

    [Fact]
    public void A_seek_landing_after_a_capture_keeps_the_capture()
    {
        // Media Foundation failed first (captured 300 s); a seek of the same pipeline lands after it.
        var point = new RetryPoint();
        Assert.True(point.Capture(point.Epoch, null, null, S(300)));
        point.StartLanded();
        Assert.Equal(S(300), point.Take());
    }

    [Fact]
    public void Retry_start_captured_before_the_skips_release_is_the_seek_in_flight()
    {
        // The window captures before it releases the skips (the release drops the in-flight and queued targets).
        var (skips, _, _) = Create();
        Assert.Equal(S(110), skips.Press(Ten, S(100), S(6000)));
        Assert.Null(skips.Press(Ten, S(100), S(6000))); // queued: 120
        var point = new RetryPoint();
        point.Capture(point.Epoch, skips.Queued, skips.InFlight, S(100));
        skips.Release("the source failed");
        Assert.Null(skips.Queued);
        Assert.Null(skips.InFlight);
        Assert.Equal(S(120), point.Take());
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
        Assert.Null(skips.OnLanded(S(110)));
        Assert.Null(skips.OnLanded(S(110)));
        Assert.Null(skips.OnLanded(S(110)));
        Assert.Equal(S(110), skips.InFlight); // none of them counted
        Assert.Equal(S(120), skips.Queued);

        Assert.Equal(S(120), skips.EndAudioSwitch()); // the switch is in effect: the queued skip is set now
        Assert.False(skips.AudioSwitchInFlight);
        Assert.Equal(S(120), skips.InFlight);
        Assert.Null(skips.OnLanded(S(120)));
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
        Assert.Null(skips.OnLanded(S(100)));

        Assert.Equal(S(120), skips.EndAudioSwitch());
        Assert.Equal(S(120), skips.InFlight);
        Assert.Null(skips.OnLanded(S(120)));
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
        Assert.Null(skips.OnLanded(S(100))); // Starting #1 of the switch (it runs at Play) is not the skip's landing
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
        Assert.Null(skips.OnLanded(S(100))); // the same expiry rule as the getter and Press: the hold ends, nothing is queued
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
