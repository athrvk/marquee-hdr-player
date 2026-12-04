using Marquee.Core.Sync;

namespace Marquee.Core.Tests.Sync;

public class SyncOffsetsTests
{
    private static TimeSpan Ms(double ms) => TimeSpan.FromMilliseconds(ms);

    [Fact]
    public void Audio_steps_by_50_and_stops_at_2_s()
    {
        Assert.Equal(new OffsetStep(Ms(2000), true), SyncOffsets.Audio(Ms(1950), SyncMove.Later));
        Assert.Equal(new OffsetStep(Ms(2000), true), SyncOffsets.Audio(Ms(2000), SyncMove.Later));
        Assert.Equal(new OffsetStep(Ms(-2000), true), SyncOffsets.Audio(Ms(-2000), SyncMove.Earlier));
        Assert.Equal(new OffsetStep(Ms(0), false), SyncOffsets.Audio(Ms(-150), SyncMove.Reset));
        Assert.Equal(new OffsetStep(Ms(-150), false), SyncOffsets.Audio(Ms(-100), SyncMove.Earlier));
        Assert.Equal(new OffsetStep(Ms(50), false), SyncOffsets.Audio(Ms(0), SyncMove.Later));
    }

    [Fact]
    public void Subtitle_steps_by_100_with_the_built_in_floor()
    {
        Assert.Equal(new OffsetStep(Ms(-1000), true), SyncOffsets.Subtitle(Ms(-900), SyncMove.Earlier, isFile: false));
        Assert.Equal(new OffsetStep(Ms(-1000), true), SyncOffsets.Subtitle(Ms(-1000), SyncMove.Earlier, isFile: false));
        Assert.Equal(new OffsetStep(Ms(-1100), false), SyncOffsets.Subtitle(Ms(-1000), SyncMove.Earlier, isFile: true));
        Assert.Equal(new OffsetStep(Ms(30000), true), SyncOffsets.Subtitle(Ms(29900), SyncMove.Later, isFile: true));
        Assert.Equal(new OffsetStep(Ms(30000), true), SyncOffsets.Subtitle(Ms(29900), SyncMove.Later, isFile: false));
        Assert.Equal(new OffsetStep(Ms(0), false), SyncOffsets.Subtitle(Ms(1300), SyncMove.Reset, isFile: false));
    }

    [Fact]
    public void Set_rounds_to_nearest_ties_away_from_zero_then_clamps()
    {
        Assert.Equal(Ms(50), SyncOffsets.SetAudio(Ms(33)).Value);
        Assert.Equal(Ms(-50), SyncOffsets.SetAudio(Ms(-25)).Value);
        Assert.Equal(Ms(50), SyncOffsets.SetAudio(Ms(25)).Value);
        Assert.Equal(Ms(0), SyncOffsets.SetAudio(Ms(24)).Value);
        Assert.Equal(new OffsetStep(Ms(2000), true), SyncOffsets.SetAudio(Ms(2500)));
        Assert.Equal(new OffsetStep(Ms(-2000), true), SyncOffsets.SetAudio(Ms(-9999)));

        Assert.Equal(Ms(200), SyncOffsets.SetSubtitle(Ms(150), isFile: true).Value);
        Assert.Equal(new OffsetStep(Ms(-1000), true), SyncOffsets.SetSubtitle(Ms(-5000), isFile: false));
        Assert.Equal(new OffsetStep(Ms(-5000), false), SyncOffsets.SetSubtitle(Ms(-5000), isFile: true));
    }

    [Fact]
    public void Subtitle_bounds_differ_for_files_and_built_in_tracks()
    {
        Assert.Equal((Ms(-30000), Ms(30000)), SyncOffsets.SubtitleBounds(isFile: true));
        Assert.Equal((Ms(-1000), Ms(30000)), SyncOffsets.SubtitleBounds(isFile: false));
    }

    [Theory]
    [InlineData(-150, "−150 ms")]
    [InlineData(2000, "+2000 ms")]
    [InlineData(0, "0 ms")]
    [InlineData(50, "+50 ms")]
    public void Audio_display_text(double ms, string expected) => Assert.Equal(expected, SyncText.AudioDisplay(Ms(ms)));

    [Theory]
    [InlineData(-500, "−0.5 s")]
    [InlineData(1300, "+1.3 s")]
    [InlineData(0, "0.0 s")]
    [InlineData(-30000, "−30.0 s")]
    public void Subtitle_display_text(double ms, string expected) => Assert.Equal(expected, SyncText.SubtitleDisplay(Ms(ms)));
}
