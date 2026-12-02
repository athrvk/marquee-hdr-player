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
    public void Dolby_decoder_hint_text() =>
        Assert.Equal("Install Dolby's decoder for Atmos objects", Notices.DolbyDecoderHint);

    [Theory]
    [InlineData("eac3", true, false, false, true)]   // E-AC-3 Atmos as PCM, not shown yet: the hint
    [InlineData("eac3", true, true, false, false)]   // the decoder is there: objects play
    [InlineData("eac3", true, false, true, false)]   // shown before on this install
    [InlineData("eac3", false, false, false, false)] // plain E-AC-3: no objects to miss
    [InlineData("truehd", true, false, false, false)] // TrueHD Atmos: not the E-AC-3 decoder's
    public void Dolby_decoder_hint_applies_only_to_eac3_atmos_as_pcm(string codec, bool atmos, bool decoder, bool shown, bool hint) =>
        Assert.Equal(hint, Notices.ShowsDolbyDecoderHint(
            new AudioTrack(1, "en", "English", codec, 6, atmos, false, false, true, 0), decoder, shown));

    [Fact]
    public void Dolby_decoder_hint_needs_an_audio_track() =>
        Assert.False(Notices.ShowsDolbyDecoderHint(null, dolbyDecoderPresent: false, alreadyShown: false));

    [Fact]
    public void Constants()
    {
        Assert.Equal("No subtitles", Notices.NoSubtitles);
        Assert.Equal("Muted", Notices.Muted);
    }

    [Fact]
    public void Resumed_names_the_position_in_the_totals_format()
    {
        Assert.Equal("Resumed from 0:42:10 · Home to start over", Notices.Resumed(new(0, 42, 10), new(1, 50, 41)));
        Assert.Equal("Resumed from 12:05 · Home to start over", Notices.Resumed(new(0, 12, 5), new(0, 45, 0)));
        Assert.Equal(TimeSpan.FromSeconds(3), Notices.ResumedLife);
    }

    [Theory]
    [InlineData(0.6, "Volume 60%")]
    [InlineData(0.025, "Volume 3%")]
    [InlineData(0.0, "Volume 0%")]
    [InlineData(1.0, "Volume 100%")]
    public void Volume_RoundsToWholePercent(double v, string expected) =>
        Assert.Equal(expected, Notices.Volume(v));
}
