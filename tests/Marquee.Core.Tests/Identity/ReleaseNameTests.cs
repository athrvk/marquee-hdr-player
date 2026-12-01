using Marquee.Core.Identity;

namespace Marquee.Core.Tests.Identity;

public class ReleaseNameTests
{
    [Theory]
    [InlineData("Northbound.S01E03.The.Pass.2160p.WEB-DL.DDP5.1.Atmos.DV.HEVC.mkv", "Northbound", null, 1, "3", "")]
    [InlineData("Northbound - S01E03 - The Pass.mkv", "Northbound", null, 1, "3", "")]
    [InlineData("northbound.s01e03.1080p.mkv", "northbound", null, 1, "3", "")]
    [InlineData("Northbound.S02E05E06.1080p.WEB.mkv", "Northbound", null, 2, "5,6", "")]
    [InlineData("Northbound.S02E05-E06.mkv", "Northbound", null, 2, "5,6", "")]
    [InlineData("Northbound.1x03.mkv", "Northbound", null, 1, "3", "")]
    [InlineData("Northbound.2019.S01E03.mkv", "Northbound", 2019, 1, "3", "")]
    [InlineData("The.Quiet.Harbour.2019.2160p.UHD.BluRay.REMUX.DV.HDR.HEVC.TrueHD.Atmos.7.1.mkv", "The Quiet Harbour", 2019, null, "", "")]
    [InlineData("Glass Orchard (2021) [2160p] [DV].mkv", "Glass Orchard", 2021, null, "", "")]
    [InlineData("Glass_Orchard_2021_1080p.mp4", "Glass Orchard", 2021, null, "", "")]
    [InlineData("Orbit.2049.2017.2160p.mkv", "Orbit 2049", 2017, null, "", "")]
    [InlineData("Lantern.Point.2003.Extended.Edition.1080p.mkv", "Lantern Point", 2003, null, "", "Extended")]
    [InlineData("Lantern.Point.2003.Directors.Cut.mkv", "Lantern Point", 2003, null, "", "Director's Cut")]
    [InlineData("holiday-video.mp4", "holiday-video", null, null, "", "")]
    [InlineData("Northbound S01E03", "Northbound", null, 1, "3", "")]
    public void Parse_ExtractsEachField(string input, string title, int? year, int? season, string episodes, string editions)
    {
        var r = ReleaseName.Parse(input);

        Assert.Equal(title, r.Title);
        Assert.Equal(year, r.Year);
        Assert.Equal(season, r.Season);
        Assert.Equal(episodes, string.Join(',', r.Episodes));
        Assert.Equal(editions, string.Join(',', r.Editions));
        Assert.Equal(season is not null, r.IsSeries);
    }

    // Arabic-Indic digits (U+0660..U+0669) are Unicode digits that int.Parse rejects; they must read as text, never throw.
    [Theory]
    [InlineData("Northbound.S١٢E٠٣.2160p.mkv")]
    [InlineData("Northbound.١x٠٣.1080p.mkv")]
    [InlineData("Northbound.S01E٠٣.mkv")]
    public void Parse_UnicodeDigits_ReturnsAResultWithoutThrowing(string input)
    {
        var r = ReleaseName.Parse(input);

        Assert.StartsWith("Northbound", r.Title);
        Assert.Null(r.Season);
        Assert.Empty(r.Episodes);
    }

    [Fact]
    public void FromRelease_KeepsTitleSeasonAndEpisodes_WithoutEpisodeTitleOrSynopsis()
    {
        var t = TitleInfo.FromRelease(ReleaseName.Parse("Northbound.2019.S01E03.The.Pass.mkv"));

        Assert.Equal(new TitleInfo("Northbound", 2019, 1, [3], null, null).Title, t.Title);
        Assert.Equal(2019, t.Year);
        Assert.Equal(1, t.Season);
        Assert.Equal([3], t.Episodes);
        Assert.Null(t.EpisodeTitle);
        Assert.Null(t.Synopsis);
    }
}
