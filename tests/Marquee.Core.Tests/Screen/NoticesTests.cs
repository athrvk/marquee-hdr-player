using Marquee.Core.Screen;
using Marquee.Core.Tracks;

namespace Marquee.Core.Tests.Screen;

public class NoticesTests
{
    private static AudioTrack Track() => new(1, "en", "English · Dolby Atmos", "eac3", 6, true, true, false, true, 0);

    [Fact]
    public void Audio_ShowsLabel() =>
        Assert.Equal("Audio · English · Dolby Atmos", Notices.Audio(Track(), false));

    [Fact]
    public void Audio_OnlyTrack_AddsSuffix() =>
        Assert.Equal("Audio · English · Dolby Atmos (only track)", Notices.Audio(Track(), true));

    [Fact]
    public void Subtitles_Off() => Assert.Equal("Subtitles · Off", Notices.Subtitles(null));

    [Fact]
    public void Subtitles_On_ShowsLabel() =>
        Assert.Equal("Subtitles · English", Notices.Subtitles(new SubtitleTrack(2, "en", "English", false, false, true)));

    [Fact]
    public void Constants()
    {
        Assert.Equal("No subtitles", Notices.NoSubtitles);
        Assert.Equal("Muted", Notices.Muted);
    }

    [Theory]
    [InlineData(0.6, "Volume 60%")]
    [InlineData(0.025, "Volume 3%")]
    [InlineData(0.0, "Volume 0%")]
    [InlineData(1.0, "Volume 100%")]
    public void Volume_RoundsToWholePercent(double v, string expected) =>
        Assert.Equal(expected, Notices.Volume(v));
}
