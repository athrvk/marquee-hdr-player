using Marquee.Core.Sync;
using Microsoft.Extensions.Time.Testing;

namespace Marquee.Core.Tests.Sync;

public class SyncSettleTests
{
    private static TimeSpan Ms(double ms) => TimeSpan.FromMilliseconds(ms);

    [Fact]
    public void A_burst_settles_once_500_ms_after_the_last_change()
    {
        var clock = new FakeTimeProvider();
        using var settle = new SyncSettle(clock);
        int raised = 0;
        settle.Settled += () => raised++;

        settle.Changed();                 // t = 0
        clock.Advance(Ms(300));
        settle.Changed();                 // t = 300
        clock.Advance(Ms(300));
        settle.Changed();                 // t = 600
        clock.Advance(Ms(499));           // t = 1099
        Assert.Equal(0, raised);
        Assert.True(settle.Running);
        clock.Advance(Ms(1));             // t = 1100
        Assert.Equal(1, raised);
        clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(1, raised);
    }

    [Fact]
    public void Running_is_true_until_the_settle()
    {
        var clock = new FakeTimeProvider();
        using var settle = new SyncSettle(clock);
        Assert.False(settle.Running);
        settle.Changed();
        Assert.True(settle.Running);
        clock.Advance(SyncSettle.Delay);
        Assert.False(settle.Running);
    }

    [Fact]
    public void A_new_change_after_a_settle_starts_a_new_period()
    {
        var clock = new FakeTimeProvider();
        using var settle = new SyncSettle(clock);
        int raised = 0;
        settle.Settled += () => raised++;
        settle.Changed();
        clock.Advance(SyncSettle.Delay);
        settle.Changed();
        clock.Advance(SyncSettle.Delay);
        Assert.Equal(2, raised);
    }

    [Fact]
    public void Flush_reports_a_pending_change_and_stops_the_timer()
    {
        var clock = new FakeTimeProvider();
        using var settle = new SyncSettle(clock);
        int raised = 0;
        settle.Settled += () => raised++;

        Assert.False(settle.Flush()); // nothing pending
        settle.Changed();
        Assert.True(settle.Flush());
        Assert.False(settle.Running);
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(0, raised);
        Assert.False(settle.Flush());
    }

    [Fact]
    public void A_handler_that_throws_does_not_break_the_next_settle()
    {
        var clock = new FakeTimeProvider();
        using var settle = new SyncSettle(clock);
        int raised = 0;
        settle.Settled += () => { raised++; throw new InvalidOperationException("handler"); };
        settle.Changed();
        clock.Advance(SyncSettle.Delay);
        settle.Changed();
        clock.Advance(SyncSettle.Delay);
        Assert.Equal(2, raised);
    }

    [Fact]
    public void After_Dispose_changes_do_nothing()
    {
        var clock = new FakeTimeProvider();
        var settle = new SyncSettle(clock);
        int raised = 0;
        settle.Settled += () => raised++;
        settle.Dispose();
        settle.Changed();
        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(0, raised);
        Assert.False(settle.Running);
    }
}
