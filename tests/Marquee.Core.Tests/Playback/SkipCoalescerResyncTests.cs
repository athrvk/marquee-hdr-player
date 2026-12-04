using Marquee.Core.Playback;
using Microsoft.Extensions.Time.Testing;

namespace Marquee.Core.Tests.Playback;

/// <summary>
/// The audio resync (M9): a seek the app issues itself, through the same coalescer as ← / →. Pure: a fake clock, no media.
/// </summary>
public class SkipCoalescerResyncTests
{
    private static readonly TimeSpan Ten = TimeSpan.FromSeconds(10);
    private static TimeSpan S(double s) => TimeSpan.FromSeconds(s);

    private static SkipCoalescer Create(FakeTimeProvider? clock = null) => new(clock ?? new FakeTimeProvider());

    [Fact]
    public void Resync_when_idle_is_in_flight_and_marked()
    {
        var skips = Create();
        Assert.True(skips.IsIdle);
        Assert.False(skips.InFlightIsResync);

        Assert.True(skips.Resync(S(9.5), S(60)));

        Assert.Equal(S(9.5), skips.InFlight);
        Assert.True(skips.InFlightIsResync);
        Assert.False(skips.IsIdle);
        Assert.Null(skips.Queued);
    }

    [Fact]
    public void Resync_is_refused_with_a_seek_in_flight_queued_or_a_switch()
    {
        // A seek in flight.
        var skips = Create();
        Assert.Equal(S(110), skips.Press(Ten, S(100), S(600)));
        Assert.False(skips.Resync(S(99.5), S(600)));
        Assert.Equal(S(110), skips.InFlight);
        Assert.False(skips.InFlightIsResync);

        // A seek in flight with a skip queued behind it.
        Assert.Null(skips.Press(Ten, S(100), S(600)));
        Assert.False(skips.Resync(S(99.5), S(600)));
        Assert.Equal(S(110), skips.InFlight);
        Assert.Equal(S(120), skips.Queued);

        // An audio switch (nothing in flight).
        var switching = Create();
        switching.BeginAudioSwitch();
        Assert.False(switching.IsIdle);
        Assert.False(switching.Resync(S(9.5), S(60)));
        Assert.Null(switching.InFlight);
        Assert.False(switching.InFlightIsResync);

        // An unknown duration (F29): refused, nothing changes.
        var unknown = Create();
        Assert.False(unknown.Resync(S(9.5), TimeSpan.Zero));
        Assert.False(unknown.Resync(S(9.5), S(-1)));
        Assert.True(unknown.IsIdle);
    }

    [Fact]
    public void A_press_during_a_resync_queues_behind_it()
    {
        var skips = Create();
        Assert.True(skips.Resync(S(9.5), S(60)));

        Assert.Null(skips.Press(Ten, S(10), S(60)));  // builds on the in-flight target, queues
        Assert.Equal(S(9.5), skips.InFlight);
        Assert.Equal(S(19.5), skips.Queued);
        Assert.True(skips.InFlightIsResync);

        Assert.Equal(S(19.5), skips.OnLanded(S(9.5))); // the resync landed: the queued skip is now in flight
        Assert.False(skips.InFlightIsResync);          // and it is an ordinary seek
        Assert.Equal(S(19.5), skips.InFlight);
    }

    [Fact]
    public void A_scrub_during_a_resync_retargets_and_takes_it_over()
    {
        var skips = Create();
        Assert.True(skips.Resync(S(9.5), S(60)));

        Assert.Equal(ScrubAction.TryRetarget, skips.Scrub(S(30), S(60)));
        Assert.True(skips.InFlightIsResync); // still the resync's seek until the source moves it
        Assert.Equal(S(30), skips.Queued);

        skips.OnRetargeted(S(30));
        Assert.False(skips.InFlightIsResync);
        Assert.Equal(S(30), skips.InFlight);
        Assert.Null(skips.Queued);
    }

    [Fact]
    public void A_resync_landing_makes_it_idle()
    {
        var skips = Create();
        Assert.True(skips.Resync(S(9.5), S(60)));
        Assert.Null(skips.OnLanded(S(9.5)));
        Assert.True(skips.IsIdle);
        Assert.False(skips.InFlightIsResync);
        Assert.Null(skips.InFlight);
    }

    [Fact]
    public void An_audio_switch_or_a_release_ends_the_mark()
    {
        var skips = Create();
        Assert.True(skips.Resync(S(9.5), S(60)));
        skips.BeginAudioSwitch();
        Assert.Null(skips.EndAudioSwitch());
        Assert.False(skips.InFlightIsResync);
        Assert.True(skips.IsIdle);

        Assert.True(skips.Resync(S(9.5), S(60)));
        skips.Release("test");
        Assert.False(skips.InFlightIsResync);
        Assert.True(skips.IsIdle);
    }

    /// <summary>
    /// Documentation, mostly: a <see cref="SeekClamp"/> target is at most the duration − 1 s, always inside the coalescer's own
    /// duration − 0.5 s clamp, so the first half can never fail. The second half passes a target the coalescer's clamp
    /// would move (d − 0.2 s): <c>Resync</c> uses it as given.
    /// </summary>
    [Fact]
    public void Resync_keeps_a_SeekClamp_target_exactly()
    {
        var skips = Create();
        var target = SeekClamp.Target(S(70), S(60));
        Assert.Equal(S(59), target);
        Assert.True(skips.Resync(target, S(60)));
        Assert.Equal(S(59), skips.InFlight);
        Assert.Null(skips.OnLanded(S(59)));

        Assert.True(skips.Resync(S(59.8), S(60)));
        Assert.Equal(S(59.8), skips.InFlight); // a press or scrub would have clamped this to 59.5
    }

    [Fact]
    public void The_landing_timeout_releases_a_resync()
    {
        var clock = new FakeTimeProvider();
        var log = new List<string>();
        var skips = new SkipCoalescer(clock, log.Add);
        Assert.True(skips.Resync(S(9.5), S(60)));

        clock.Advance(SkipCoalescer.LandingTimeout);

        Assert.True(skips.IsIdle);
        Assert.False(skips.InFlightIsResync);
        Assert.Null(skips.InFlight);
        Assert.Contains(log, l => l.Contains("no landing within"));
        Assert.True(skips.Resync(S(9.5), S(60))); // and a new one is accepted
    }

    [Fact]
    public void A_late_resume_jump_may_go_over_a_resync_but_not_over_a_seek_of_the_users()
    {
        // Idle: it may go.
        var skips = Create();
        Assert.True(skips.LateJumpMayGo);

        // A resync in flight: it may go (the jump then retargets the resync's seek and takes it over: not lost).
        Assert.True(skips.Resync(S(9.5), S(60)));
        Assert.True(skips.LateJumpMayGo);
        Assert.Equal(ScrubAction.TryRetarget, skips.Scrub(S(30), S(60)));
        skips.OnRetargeted(S(30));
        Assert.Equal(S(30), skips.InFlight);
        Assert.False(skips.InFlightIsResync);
        Assert.False(skips.LateJumpMayGo); // now an ordinary seek is in flight

        // A resync with a skip queued behind it: dropped, the user's press came first.
        var queued = Create();
        Assert.True(queued.Resync(S(9.5), S(60)));
        Assert.Null(queued.Press(Ten, S(10), S(60)));
        Assert.False(queued.LateJumpMayGo);

        // An ordinary seek in flight.
        var seeking = Create();
        Assert.Equal(S(110), seeking.Press(Ten, S(100), S(600)));
        Assert.False(seeking.LateJumpMayGo);
    }
}
