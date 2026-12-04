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
}
