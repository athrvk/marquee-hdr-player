using Marquee.Core.Playback;
using Microsoft.Extensions.Time.Testing;

namespace Marquee.Core.Tests.Playback;

/// <summary>The ← / → step sizes (owner ruling 4). Pure: no media clips.</summary>
public class SkipCoalescerStepTests
{
    private static TimeSpan S(double s) => TimeSpan.FromSeconds(s);

    [Fact]
    public void Back_is_5_s_and_forward_is_10_s()
    {
        Assert.Equal(S(5), SkipCoalescer.BackStep);
        Assert.Equal(S(10), SkipCoalescer.ForwardStep);

        var skips = new SkipCoalescer(new FakeTimeProvider());
        Assert.Equal(S(95), skips.Press(-SkipCoalescer.BackStep, S(100), S(600)));
        Assert.Null(skips.OnLanded(S(95)));
        Assert.Equal(S(110), skips.Press(SkipCoalescer.ForwardStep, S(100), S(600)));
        Assert.Null(skips.OnLanded(S(110)));

        // The existing clamping holds for both steps.
        Assert.Equal(TimeSpan.Zero, skips.Press(-SkipCoalescer.BackStep, S(3), S(600)));
        Assert.Null(skips.OnLanded(TimeSpan.Zero));
        Assert.Equal(S(599.5), skips.Press(SkipCoalescer.ForwardStep, S(595), S(600)));
    }
}
