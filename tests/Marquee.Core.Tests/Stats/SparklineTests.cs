using Marquee.Core.Stats;

namespace Marquee.Core.Tests.Stats;

public class SparklineTests
{
    private const double W = 120, H = 14;
    private const int Slots = 60;

    private static IReadOnlyList<(double X, double Y)> Points(params double[] values) => Sparkline.Points(values, W, H, Slots);

    [Fact]
    public void No_samples_no_points()
    {
        Assert.Empty(Points());
    }

    [Fact]
    public void The_newest_sample_sits_at_the_right_edge_one_slot_per_sample_back()
    {
        var p = Points(1, 2, 3);
        double step = (W - 2 * Sparkline.Inset) / (Slots - 1);
        Assert.Equal(W - Sparkline.Inset, p[2].X, 9);
        Assert.Equal(W - Sparkline.Inset - step, p[1].X, 9);
        Assert.Equal(W - Sparkline.Inset - 2 * step, p[0].X, 9);
    }

    [Fact]
    public void A_full_ring_spans_the_box()
    {
        var p = Points(Enumerable.Range(1, Slots).Select(i => (double)i).ToArray());
        Assert.Equal(Sparkline.Inset, p[0].X, 9);
        Assert.Equal(W - Sparkline.Inset, p[^1].X, 9);
    }

    [Fact]
    public void The_maximum_touches_the_top_and_zero_the_bottom()
    {
        var p = Points(0, 5, 10);
        Assert.Equal(H - Sparkline.Inset, p[0].Y, 9);
        Assert.Equal(H / 2, p[1].Y, 9);
        Assert.Equal(Sparkline.Inset, p[2].Y, 9);
    }

    [Fact]
    public void A_flat_series_is_drawn_at_mid_height()
    {
        var p = Points(5, 5, 5, 5);
        Assert.All(p, point => Assert.Equal(H / 2, point.Y, 9));
    }

    [Fact]
    public void A_nearly_flat_series_is_drawn_at_mid_height()
    {
        var p = Points(7.40, 7.41, 7.39, 7.40);
        Assert.All(p, point => Assert.Equal(H / 2, point.Y, 9));
    }

    [Fact]
    public void A_spread_past_the_tolerance_is_scaled()
    {
        var p = Points(9.5, 10); // 5 % of the maximum
        Assert.Equal(H - Sparkline.Inset - 0.95 * (H - 2 * Sparkline.Inset), p[0].Y, 9);
        Assert.Equal(Sparkline.Inset, p[1].Y, 9);
    }

    [Fact]
    public void A_single_sample_is_flat()
    {
        Assert.Equal(H / 2, Points(7.4)[0].Y, 9);
    }

    [Fact]
    public void All_zero_is_on_the_bottom()
    {
        var p = Points(0, 0, 0);
        Assert.All(p, point => Assert.Equal(H - Sparkline.Inset, point.Y, 9));
    }

    [Fact]
    public void Non_finite_and_negative_samples_count_as_zero()
    {
        var p = Points(double.NaN, -3, double.PositiveInfinity, 4);
        Assert.Equal(H - Sparkline.Inset, p[0].Y, 9);
        Assert.Equal(H - Sparkline.Inset, p[1].Y, 9);
        Assert.Equal(H - Sparkline.Inset, p[2].Y, 9);
        Assert.Equal(Sparkline.Inset, p[3].Y, 9);
    }
}
