using Marquee.Core.Sync;

namespace Marquee.Core.Tests.Sync;

public class AudioResyncTests
{
    private static TimeSpan S(double s) => TimeSpan.FromSeconds(s);

    /// <summary>A wanted −150 ms not yet in effect, on a playing, seekable item at 10 s of 60 s: the default "issue" case.</summary>
    private static ResyncInput In(TimeSpan? wanted = null, TimeSpan? inEffect = null, bool canSync = true, bool canSeek = true,
        bool finished = false, bool settling = false, bool busy = false, bool startPending = false, bool paused = false,
        double position = 10, double duration = 60) =>
        new(wanted ?? TimeSpan.FromMilliseconds(-150), inEffect ?? TimeSpan.Zero, canSync, canSeek, finished, settling, busy,
            startPending, paused, S(position), S(duration));

    private static AudioResync Armed()
    {
        var r = new AudioResync();
        r.Arm();
        return r;
    }

    [Fact]
    public void Not_armed_is_idle()
    {
        var r = new AudioResync();
        Assert.False(r.Armed);
        Assert.Equal(ResyncOutcome.Idle, r.Check(In()).Outcome);
    }

    [Fact]
    public void Disarm_drops_an_armed_resync()
    {
        var r = Armed();
        r.Disarm();
        Assert.False(r.Armed);
        Assert.Equal(ResyncOutcome.Idle, r.Check(In(inEffect: TimeSpan.FromMilliseconds(-150))).Outcome); // no "not needed"
    }

    [Fact]
    public void A_burst_gives_one_issue()
    {
        var r = Armed();
        Assert.Equal(ResyncOutcome.Settling, r.Check(In(settling: true)).Outcome);
        Assert.True(r.Armed);

        var issue = r.Check(In());
        Assert.Equal(ResyncOutcome.Issue, issue.Outcome);
        Assert.Equal(S(9.5), issue.Target);
        Assert.False(r.Armed);

        Assert.Equal(ResyncOutcome.Idle, r.Check(In()).Outcome);
    }

    [Fact]
    public void Nothing_to_do_when_a_seek_or_switch_bound_it()
    {
        var r = Armed();
        Assert.Equal(ResyncOutcome.NotNeeded, r.Check(In(wanted: TimeSpan.FromMilliseconds(-150), inEffect: TimeSpan.FromMilliseconds(-150))).Outcome);
        Assert.False(r.Armed);
    }

    [Fact]
    public void A_seek_in_flight_keeps_it_armed_until_its_landing()
    {
        var r = Armed();
        Assert.Equal(ResyncOutcome.Busy, r.Check(In(busy: true)).Outcome);
        Assert.True(r.Armed);
        Assert.Equal(ResyncOutcome.Busy, r.Check(In(busy: true)).Outcome);
        Assert.Equal(ResyncOutcome.Issue, r.Check(In()).Outcome);
        Assert.False(r.Armed);
    }

    [Fact]
    public void A_pending_start_holds_the_resync_like_a_seek_in_flight()
    {
        var r = Armed();
        Assert.Equal(ResyncOutcome.Busy, r.Check(In(startPending: true)).Outcome);
        Assert.True(r.Armed);
        Assert.Equal(ResyncOutcome.Issue, r.Check(In()).Outcome);
    }

    [Fact]
    public void Held_while_paused_and_issued_after_play()
    {
        var r = Armed();
        Assert.Equal(ResyncOutcome.Held, r.Check(In(paused: true)).Outcome);
        Assert.True(r.Armed);
        Assert.Equal(ResyncOutcome.Issue, r.Check(In(paused: false)).Outcome);
    }

    [Fact]
    public void None_on_the_finished_card()
    {
        var r = Armed();
        Assert.Equal(ResyncOutcome.Finished, r.Check(In(finished: true)).Outcome);
        Assert.False(r.Armed);
    }

    [Fact]
    public void CantSeek_and_NoVideo_disarm()
    {
        var r = Armed();
        Assert.Equal(ResyncOutcome.CantSeek, r.Check(In(canSeek: false)).Outcome);
        Assert.False(r.Armed);

        r.Arm();
        Assert.Equal(ResyncOutcome.NoVideo, r.Check(In(canSync: false)).Outcome);
        Assert.False(r.Armed);
    }

    [Fact]
    public void The_order_of_the_lines_decides_which_outcome_wins()
    {
        // NoVideo beats everything; NotNeeded beats CantSeek; CantSeek beats Finished; Finished beats Settling and Busy.
        Assert.Equal(ResyncOutcome.NoVideo, Armed().Check(In(canSync: false, canSeek: false, finished: true, settling: true)).Outcome);
        Assert.Equal(ResyncOutcome.NotNeeded, Armed().Check(In(wanted: TimeSpan.Zero, inEffect: TimeSpan.Zero, canSeek: false)).Outcome);
        Assert.Equal(ResyncOutcome.CantSeek, Armed().Check(In(canSeek: false, finished: true)).Outcome);
        Assert.Equal(ResyncOutcome.Finished, Armed().Check(In(finished: true, settling: true, busy: true)).Outcome);
        Assert.Equal(ResyncOutcome.Settling, Armed().Check(In(settling: true, busy: true, paused: true)).Outcome);
        Assert.Equal(ResyncOutcome.Busy, Armed().Check(In(busy: true, paused: true)).Outcome);
    }

    [Fact]
    public void No_target_disarms()
    {
        var r = Armed();
        Assert.Equal(ResyncOutcome.NoTarget, r.Check(In(position: 0.3, duration: 1)).Outcome);
        Assert.False(r.Armed);
    }

    [Fact]
    public void No_loop_after_an_issue()
    {
        var r = Armed();
        Assert.Equal(ResyncOutcome.Issue, r.Check(In()).Outcome);
        // The same unequal input again (the offset is still not in effect): nothing, because it is disarmed.
        Assert.Equal(ResyncOutcome.Idle, r.Check(In()).Outcome);
        Assert.Equal(ResyncOutcome.Idle, r.Check(In()).Outcome);
    }

    [Theory]
    [InlineData(10, 60, 9.5)]
    [InlineData(0.2, 60, 0.7)]
    [InlineData(59.8, 60, 59.0)]
    [InlineData(0.5, 60, 0.0)]
    public void Target_is_half_a_second_away_from_the_position(double position, double duration, double expected)
    {
        var t = AudioResync.Target(S(position), S(duration));
        Assert.Equal(S(expected), t);
    }

    [Theory]
    [InlineData(0.3, 1)]
    [InlineData(0.0, 0.4)]
    [InlineData(10, 0)]
    [InlineData(10, -1)]
    public void Target_is_null_when_no_seek_would_be_far_enough(double position, double duration) =>
        Assert.Null(AudioResync.Target(S(position), S(duration)));
}
