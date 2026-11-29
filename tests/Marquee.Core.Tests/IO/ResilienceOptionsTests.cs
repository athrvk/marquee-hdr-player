using Marquee.Core.IO;

namespace Marquee.Core.Tests.IO;

public class ResilienceOptionsTests
{
    [Fact]
    public void Default_pins_the_resilience_constants()
    {
        var o = ResilienceOptions.Default;

        Assert.Equal(TimeSpan.FromSeconds(8), o.StallTimeout);
        Assert.Equal([TimeSpan.FromSeconds(0.5), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4)], o.Backoff);
        Assert.Equal(TimeSpan.FromSeconds(90), o.GiveUpAfter);
        Assert.Equal(64L * 1024 * 1024, o.ReadAheadBytes);
    }

    [Fact]
    public void Backoff_repeats_the_last_value_after_the_list_runs_out()
    {
        var o = ResilienceOptions.Default;

        Assert.Equal(
            [0.5, 1, 2, 4, 4, 4, 4],
            Enumerable.Range(1, 7).Select(a => o.BackoffFor(a).TotalSeconds));
        Assert.Equal(TimeSpan.FromSeconds(4), o.BackoffFor(1000));
    }

    [Fact]
    public void Empty_backoff_means_no_wait()
    {
        var o = ResilienceOptions.Default with { Backoff = [] };

        Assert.Equal(TimeSpan.Zero, o.BackoffFor(3));
    }
}
