using Marquee.Core.Demux;
using Marquee.Core.Identity;
using Marquee.Core.Screen;
using Marquee.Core.Tracks;

namespace Marquee.Core.Tests.Screen;

public class CardModelTests
{
    private const int Bt709 = 1;
    private const int Pq = 16;
    private const int Hlg = 18;

    private static StreamInfo Video(int transfer, DoviConfig? dovi, int width = 0, int height = 0) => new(
        0, StreamKind.Video, "hevc", null, null, true, false, false, false, false,
        0, 0, 0, 0, 0, width, height, 23.976, transfer, 9, 9, 1, [], dovi);

    private static AudioTrack Audio(string? lang, int channels, bool atmos = false, bool objects = false) =>
        new(1, lang, "label", "eac3", channels, atmos, objects, false, true, 0);

    private static SubtitleTrack Sub() => new(2, "en", "English", false, false, true);

    private static string[] Texts(IReadOnlyList<Chip> chips) => chips.Select(c => c.Text).ToArray();

    [Fact]
    public void DolbyVisionInstalled_ShowsDolbyVision() =>
        Assert.Equal(["DOLBY VISION"], Texts(CardModel.Chips(Video(Bt709, new DoviConfig(8, 6, 1, true, false)), true, null, null)));

    [Fact]
    public void DolbyVisionNotInstalled_WithPq_ShowsHdr10() =>
        Assert.Equal(["HDR10"], Texts(CardModel.Chips(Video(Pq, new DoviConfig(8, 6, 1, true, false)), false, null, null)));

    [Fact]
    public void DolbyVision7_WithPq_ShowsHdr10() =>
        Assert.Equal(["HDR10"], Texts(CardModel.Chips(Video(Pq, new DoviConfig(7, 6, 6, true, true)), true, null, null)));

    [Fact]
    public void Hlg_ShowsHlg() =>
        Assert.Equal(["HLG"], Texts(CardModel.Chips(Video(Hlg, null), true, null, null)));

    [Fact]
    public void Sdr_HasNoPictureChip() =>
        Assert.Empty(CardModel.Chips(Video(Bt709, null), true, null, null));

    [Fact]
    public void NoVideo_NoAudio_NoChips() =>
        Assert.Empty(CardModel.Chips(null, true, null, null));

    [Theory]
    [InlineData(8, "7.1")]
    [InlineData(6, "5.1")]
    [InlineData(2, "STEREO")]
    [InlineData(1, "STEREO")]
    public void AudioChip_ByChannels(int channels, string expected) =>
        Assert.Equal([expected], Texts(CardModel.Chips(null, true, Audio(null, channels), null)));

    [Theory]
    [InlineData(0)] // unknown: no chip rather than a guessed STEREO
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(7)]
    public void AudioChip_UnknownOrOtherChannelCounts_NoChip(int channels) =>
        Assert.Empty(Texts(CardModel.Chips(null, true, Audio(null, channels), null)));

    [Fact]
    public void AudioChip_OtherChannelCounts_None() =>
        Assert.Empty(CardModel.Chips(null, true, Audio(null, 4), null));

    [Fact]
    public void AudioChip_PlayingObjects_ShowsAtmos() =>
        Assert.Equal(["ATMOS"], Texts(CardModel.Chips(null, true, Audio(null, 6, atmos: true, objects: true), null)));

    [Fact]
    public void AudioChip_AtmosWithoutObjects_FallsBackToChannels() =>
        Assert.Equal(["7.1"], Texts(CardModel.Chips(null, true, Audio(null, 8, atmos: true, objects: false), null)));

    [Theory]
    [InlineData(7680, "8K")]
    [InlineData(7679, "4K")]
    [InlineData(3840, "4K")]
    [InlineData(3200, "4K")]
    [InlineData(3199, "2K")]
    [InlineData(2560, "2K")]
    [InlineData(2048, "2K")]
    [InlineData(2047, "HD")]
    [InlineData(1920, "HD")]
    [InlineData(1280, "HD")]
    [InlineData(1279, "SD")]
    [InlineData(720, "SD")]
    public void ResolutionChip_ByCodedWidth(int width, string expected) =>
        Assert.Equal([expected], Texts(CardModel.Chips(Video(Bt709, null, width, 1000), true, null, null)));

    [Fact]
    public void ResolutionChip_UnknownWidth_NoChip() =>
        Assert.Empty(CardModel.Chips(Video(Bt709, null, 0, 0), true, null, null));

    [Fact]
    public void ResolutionChip_ScopeFilm_UsesWidthNotHeight() =>
        Assert.Equal(["4K"], Texts(CardModel.Chips(Video(Bt709, null, 3840, 1920), true, null, null)));

    [Fact]
    public void ResolutionChip_NoVideo_NoChip() =>
        Assert.Equal(["ATMOS"], Texts(CardModel.Chips(null, true, Audio(null, 6, atmos: true, objects: true), null)));

    [Fact]
    public void FullChipOrder_Resolution_Picture_Audio_Language()
    {
        var chips = CardModel.Chips(Video(Bt709, new DoviConfig(8, 6, 1, true, false), 3840, 2160), true,
            Audio("eng", 6, atmos: true, objects: true), Sub());
        Assert.Equal(["4K", "DOLBY VISION", "ATMOS", "EN · CC"], Texts(chips));
        Assert.Equal([false, false, false, true], chips.Select(c => c.OpensPanel).ToArray());
    }

    [Fact]
    public void LanguageChip_OpensPanel_OthersDoNot()
    {
        var chips = CardModel.Chips(Video(Pq, null, 1920, 1080), true, Audio("eng", 6), null);
        Assert.Equal(["HD", "HDR10", "5.1", "EN"], Texts(chips));
        Assert.Equal([false, false, false, true], chips.Select(c => c.OpensPanel).ToArray());
    }

    [Fact]
    public void LanguageChip_WithSubtitles_AddsCc() =>
        Assert.Equal(["5.1", "EN · CC"], Texts(CardModel.Chips(null, true, Audio("en", 6), Sub())));

    [Fact]
    public void UntaggedAudio_WithSubtitles_ShowsCcOnly()
    {
        var chips = CardModel.Chips(null, true, Audio(null, 4), Sub());
        Assert.Equal(["CC"], Texts(chips));
        Assert.True(chips[0].OpensPanel);
    }

    [Fact]
    public void UntaggedAudio_NoSubtitles_NoLanguageChip() =>
        Assert.Equal(["5.1"], Texts(CardModel.Chips(null, true, Audio("und", 6), null)));

    [Fact]
    public void Elapsed_LongTotal_UsesHours() =>
        Assert.Equal("0:42:10", CardModel.Elapsed(new TimeSpan(0, 0, 42, 10, 900), new TimeSpan(1, 50, 41)));

    [Fact]
    public void Remaining_IsFloorTotalMinusFloorPosition() =>
        Assert.Equal("−1:08:31", CardModel.Remaining(new TimeSpan(0, 0, 42, 10, 900), new TimeSpan(1, 50, 41)));

    [Fact]
    public void Remaining_ShortTotal() =>
        Assert.Equal("−0:10", CardModel.Remaining(TimeSpan.FromMilliseconds(400), TimeSpan.FromSeconds(10)));

    [Fact]
    public void Total_LongTotal() =>
        Assert.Equal("1:50:41", CardModel.Total(new TimeSpan(1, 50, 41)));

    [Fact]
    public void Elapsed_ShortTotal() =>
        Assert.Equal("0:05", CardModel.Elapsed(TimeSpan.FromSeconds(5), new TimeSpan(0, 8, 31)));

    [Fact]
    public void UnknownTotal_RemainingAndTotalNull_ElapsedByPosition()
    {
        Assert.Null(CardModel.Remaining(TimeSpan.FromSeconds(5), TimeSpan.Zero));
        Assert.Null(CardModel.Total(TimeSpan.Zero));
        Assert.Null(CardModel.Total(TimeSpan.FromSeconds(-1)));
        Assert.Equal("0:05", CardModel.Elapsed(TimeSpan.FromSeconds(5), TimeSpan.Zero));
        Assert.Equal("1:00:00", CardModel.Elapsed(TimeSpan.FromHours(1), TimeSpan.Zero));
    }

    [Fact]
    public void EpisodeLine_FormatsSeasonEpisodeAndTitle()
    {
        Assert.Equal("S1 · E3 \"The Pass\"", CardModel.EpisodeLine(new TitleInfo("Northbound", null, 1, [3], "The Pass", null)));
        Assert.Equal("S1 · E3", CardModel.EpisodeLine(new TitleInfo("Northbound", null, 1, [3], null, null)));
        Assert.Equal("S2 · E5–6", CardModel.EpisodeLine(new TitleInfo("Northbound", null, 2, [5, 6], null, null)));
        Assert.Null(CardModel.EpisodeLine(new TitleInfo("Glass Orchard", 2021, null, [], null, "…")));
    }

    [Fact]
    public void FinishedLine_NamesTheTitleWhenKnown()
    {
        Assert.Equal("Finished", CardModel.FinishedLine(null));
        Assert.Equal("Finished · Glass Orchard", CardModel.FinishedLine(new TitleInfo("Glass Orchard", 2021, null, [], null, null)));
        Assert.Equal("Finished · Northbound · S1 E3", CardModel.FinishedLine(new TitleInfo("Northbound", null, 1, [3], "The Pass", null)));
    }

    [Fact]
    public void UpNextLine_AddsTheEpisodeNameWhenKnown()
    {
        Assert.Equal("Up next: S1 · E5", CardModel.UpNextLine(1, 5, null));
        Assert.Equal("Up next: S1 · E5", CardModel.UpNextLine(1, 5, " "));
        Assert.Equal("Up next: S2 · E1 · The Thaw", CardModel.UpNextLine(2, 1, "The Thaw"));
    }
}
