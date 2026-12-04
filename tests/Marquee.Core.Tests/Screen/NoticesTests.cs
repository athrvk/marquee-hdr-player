using Marquee.Core.Chapters;
using Marquee.Core.Screen;
using Marquee.Core.Sync;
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

    private static TimeSpan Ms(double ms) => TimeSpan.FromMilliseconds(ms);

    [Fact]
    public void Audio_offset_notices()
    {
        Assert.Equal("Audio \u2212150 ms", Notices.AudioOffset(new OffsetStep(Ms(-150), false), fromNextItem: false));
        Assert.Equal("Audio +2000 ms (limit)", Notices.AudioOffset(new OffsetStep(Ms(2000), true), fromNextItem: false));
        Assert.Equal("Audio 0 ms", Notices.AudioOffset(new OffsetStep(Ms(0), false), fromNextItem: false));
        Assert.Equal("Audio \u2212150 ms \u00b7 from the next item", Notices.AudioOffset(new OffsetStep(Ms(-150), false), fromNextItem: true));
        Assert.Equal("Audio \u22122000 ms (limit) \u00b7 from the next item", Notices.AudioOffset(new OffsetStep(Ms(-2000), true), fromNextItem: true));
    }

    [Fact]
    public void Subtitle_offset_notices()
    {
        Assert.Equal("Subtitles \u22120.5 s", Notices.SubtitleOffset(new OffsetStep(Ms(-500), false), isFile: false));
        Assert.Equal("Subtitles +1.3 s", Notices.SubtitleOffset(new OffsetStep(Ms(1300), false), isFile: true));
        Assert.Equal("Subtitles \u22121.0 s (limit for built-in subtitles)", Notices.SubtitleOffset(new OffsetStep(Ms(-1000), true), isFile: false));
        Assert.Equal("Subtitles +30.0 s (limit)", Notices.SubtitleOffset(new OffsetStep(Ms(30000), true), isFile: false));
        Assert.Equal("Subtitles +30.0 s (limit)", Notices.SubtitleOffset(new OffsetStep(Ms(30000), true), isFile: true));
        Assert.Equal("Subtitles \u221230.0 s (limit)", Notices.SubtitleOffset(new OffsetStep(Ms(-30000), true), isFile: true));
        Assert.Equal("Subtitles 0.0 s", Notices.SubtitleOffset(new OffsetStep(Ms(0), false), isFile: false));
    }

    [Fact]
    public void No_video_to_sync_text() => Assert.Equal("No video to sync audio to", Notices.NoVideoToSync);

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

    [Fact]
    public void Chapter_names_the_place_and_the_title()
    {
        Assert.Equal("Chapter 4 / 12 \u00b7 The Harbour", Notices.Chapter(new Chapter(4, TimeSpan.FromSeconds(760), TimeSpan.FromSeconds(900), "The Harbour"), 12));
        Assert.Equal("Last chapter", Notices.LastChapter);
    }

    [Theory]
    [InlineData(0.6, "Volume 60%")]
    [InlineData(0.025, "Volume 3%")]
    [InlineData(0.0, "Volume 0%")]
    [InlineData(1.0, "Volume 100%")]
    public void Volume_RoundsToWholePercent(double v, string expected) =>
        Assert.Equal(expected, Notices.Volume(v));
}
