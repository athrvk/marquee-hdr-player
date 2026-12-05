using Marquee.Core.Update;

namespace Marquee.Core.Tests.Update;

public sealed class UpdateScheduleTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

    [Fact] public void Due_with_no_record() => Assert.True(UpdateSchedule.IsDue(null, Now));

    [Fact]
    public void Due_at_exactly_24_h_and_after()
    {
        Assert.True(UpdateSchedule.IsDue(Now - TimeSpan.FromHours(24), Now));
        Assert.True(UpdateSchedule.IsDue(Now - TimeSpan.FromHours(25), Now));
    }

    [Fact]
    public void Not_due_at_23_h_59_m()
        => Assert.False(UpdateSchedule.IsDue(Now - TimeSpan.FromMinutes(23 * 60 + 59), Now));

    [Fact]
    public void Not_due_just_after_a_check() => Assert.False(UpdateSchedule.IsDue(Now, Now));

    [Fact]
    public void Due_when_the_record_is_in_the_future()
        => Assert.True(UpdateSchedule.IsDue(Now + TimeSpan.FromMinutes(1), Now));
}