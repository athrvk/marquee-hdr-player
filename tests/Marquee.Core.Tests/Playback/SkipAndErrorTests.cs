using Marquee.Core.Playback;

namespace Marquee.Core.Tests.Playback;

public class SkipAndErrorTests
{
    private static readonly TimeSpan Ten = TimeSpan.FromSeconds(10);
    private static TimeSpan S(double s) => TimeSpan.FromSeconds(s);

    [Fact]
    public void First_press_uses_the_current_position()
    {
        Assert.Equal(S(1810), SkipPlanner.Next(S(1800), Ten, S(6000), null, TimeSpan.Zero));
        Assert.Equal(S(1790), SkipPlanner.Next(S(1800), -Ten, S(6000), null, TimeSpan.Zero));
    }

    [Fact]
    public void Repeats_within_500ms_chain_on_the_pending_target()
    {
        Assert.Equal(S(1820), SkipPlanner.Next(S(1800), Ten, S(6000), S(1810), S(0.2)));
    }

    [Fact]
    public void After_500ms_the_current_position_is_used_again()
    {
        Assert.Equal(S(1910), SkipPlanner.Next(S(1900), Ten, S(6000), S(1810), S(0.5)));
    }

    [Fact]
    public void Skip_clamps_to_zero_and_half_a_second_before_the_end_and_ignores_unknown_duration()
    {
        Assert.Equal(TimeSpan.Zero, SkipPlanner.Next(S(4), -Ten, S(60), null, TimeSpan.Zero));
        Assert.Equal(S(59.5), SkipPlanner.Next(S(55), Ten, S(60), null, TimeSpan.Zero));
        Assert.Null(SkipPlanner.Next(S(5), Ten, TimeSpan.Zero, null, TimeSpan.Zero));
    }

    [Theory]
    [InlineData(null, "Stream stopped responding")]
    [InlineData("gave up after 90 s: Connection refused (10.0.0.5:8080)", "Stream stopped responding")]
    [InlineData("stalled for 8 s", "Stream stopped responding")]
    [InlineData("HTTP 503", "Server returned an error (HTTP 503)")]
    [InlineData("gave up after 90 s: HTTP 502", "Server returned an error (HTTP 502)")]
    [InlineData("HTTP 416", "Server returned an error (HTTP 416)")]
    [InlineData("server does not support seeking", "Server doesn't support seeking")]
    [InlineData("InvalidDataException: bad box at host:80", "Playback stopped unexpectedly")]
    [InlineData("something odd", "Playback stopped unexpectedly")]
    public void Detail_maps_to_a_friendly_line(string? detail, string expected)
    {
        Assert.Equal(expected, ErrorMessages.From(detail));
    }
}
