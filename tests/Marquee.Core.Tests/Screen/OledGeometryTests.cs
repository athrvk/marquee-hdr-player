using Marquee.Core.Screen;

namespace Marquee.Core.Tests.Screen;

public class OledGeometryTests
{
    [Theory]
    [InlineData(1.0)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    [InlineData(1.75)]
    [InlineData(2.0)]
    public void A_snapped_shift_is_whole_physical_pixels_within_half_a_pixel(double scale)
    {
        for (int dip = -3; dip <= 3; dip++)
        {
            double v = OledGeometry.SnapToPixels(dip, scale);
            Assert.Equal(Math.Round(v * scale), v * scale, 9);
            Assert.True(Math.Abs(v - dip) <= 0.5 / scale + 1e-9);
        }
    }

    [Fact]
    public void Zero_stays_zero() => Assert.Equal(0, OledGeometry.SnapToPixels(0, 1.5));

    [Fact]
    public void At_150_percent_one_DIP_is_two_pixels() => Assert.Equal(2 / 1.5, OledGeometry.SnapToPixels(1, 1.5), 9);

    [Fact]
    public void A_bad_scale_is_one()
    {
        Assert.Equal(3, OledGeometry.SnapToPixels(3, 0));
        Assert.Equal(3, OledGeometry.SnapToPixels(3, double.NaN));
    }

    [Fact]
    public void The_positions_table()
    {
        Assert.Equal((0, 0), OledGeometry.PositionAt(0));
        Assert.Equal((0, -1), OledGeometry.PositionAt(1));
        Assert.Equal((0, -2), OledGeometry.PositionAt(2));
        Assert.Equal((0, -3), OledGeometry.PositionAt(3));
        Assert.Equal((3, -3), OledGeometry.PositionAt(6));
        Assert.Equal((3, 3), OledGeometry.PositionAt(12));
        Assert.Equal((-3, 3), OledGeometry.PositionAt(18));
        Assert.Equal((-3, -3), OledGeometry.PositionAt(24));
        Assert.Equal((-1, -3), OledGeometry.PositionAt(26));
        Assert.Equal((0, -3), OledGeometry.PositionAt(27));
    }

    [Fact]
    public void Every_step_moves_one_DIP_in_one_axis_within_three()
    {
        for (long s = 0; s <= OledGeometry.LeadIn + 3 * OledGeometry.RingLength; s++)
        {
            var (x, y) = OledGeometry.PositionAt(s);
            var (nx, ny) = OledGeometry.PositionAt(s + 1);
            Assert.Equal(1, Math.Abs(nx - x) + Math.Abs(ny - y));
            Assert.True(Math.Abs(x) <= 3 && Math.Abs(y) <= 3);
        }
    }

    [Fact]
    public void The_ring_is_24_distinct_edge_positions()
    {
        var ring = Enumerable.Range(OledGeometry.LeadIn, OledGeometry.RingLength).Select(s => OledGeometry.PositionAt(s)).ToList();
        Assert.Equal(24, ring.Distinct().Count());
        Assert.All(ring, p => Assert.Equal(3, Math.Max(Math.Abs(p.X), Math.Abs(p.Y))));
    }
}
