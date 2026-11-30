using Marquee.Core.Screen;

namespace Marquee.Core.Tests.Screen;

public class VolumeCurveTests
{
    [Fact]
    public void Ends_map_to_silence_and_full()
    {
        Assert.Equal(0.0, VolumeCurve.ToPlayer(0));
        Assert.Equal(1.0, VolumeCurve.ToPlayer(100));
        Assert.Equal(0, VolumeCurve.FromPlayer(0.0));
        Assert.Equal(100, VolumeCurve.FromPlayer(1.0));
    }

    [Fact]
    public void The_player_volume_is_the_shown_percentage_cubed()
    {
        Assert.Equal(0.064, VolumeCurve.ToPlayer(40), precision: 12);
        Assert.Equal(0.125, VolumeCurve.ToPlayer(50), precision: 12);
        Assert.Equal(40, VolumeCurve.FromPlayer(0.064));
    }

    [Fact]
    public void Every_5_percent_step_survives_a_round_trip()
    {
        for (int p = 0; p <= 100; p += 5) Assert.Equal(p, VolumeCurve.FromPlayer(VolumeCurve.ToPlayer(p)));
    }

    [Theory]
    [InlineData(-5, 0.0)]
    [InlineData(105, 1.0)]
    public void ToPlayer_clamps_to_0_100(int percent, double expected) => Assert.Equal(expected, VolumeCurve.ToPlayer(percent));

    [Theory]
    [InlineData(-0.5, 0)]
    [InlineData(1.5, 100)]
    [InlineData(double.NaN, 0)]
    public void FromPlayer_clamps_to_0_1(double volume, int expected) => Assert.Equal(expected, VolumeCurve.FromPlayer(volume));
}
