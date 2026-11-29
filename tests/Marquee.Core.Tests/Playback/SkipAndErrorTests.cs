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
}
