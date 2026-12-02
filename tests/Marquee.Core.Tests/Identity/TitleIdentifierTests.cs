using Marquee.Core.Identity;

namespace Marquee.Core.Tests.Identity;

public class TitleIdentifierTests
{
    private const string FileName = "Northbound.S01E03.The.Pass.2160p.WEB-DL.DDP5.1.Atmos.DV.HEVC.mkv";

    [Fact]
    public async Task Identify_uses_the_cinemeta_answer()
    {
        using var kit = new CinemetaTestKit();
        kit.RespondNorthbound();

        var info = await TitleIdentifier.IdentifyAsync(FileName, kit.Client, CancellationToken.None);

        Assert.Equal(new TitleInfo("Northbound", 2019, 1, [3], "The Pass", "A crew crosses the range."), info,
            new TitleInfoComparer());
    }

    [Fact]
    public async Task Identify_falls_back_to_the_cleaned_name()
    {
        using var kit = new CinemetaTestKit();
        kit.Stub.Respond(CinemetaTestKit.NorthboundSearch, 200, "{\"metas\":[]}");

        var info = await TitleIdentifier.IdentifyAsync(FileName, kit.Client, CancellationToken.None);

        Assert.Equal(new TitleInfo("Northbound", null, 1, [3], null, null), info, new TitleInfoComparer());
    }

    [Fact]
    public async Task Identify_falls_back_when_cinemeta_is_down()
    {
        using var kit = new CinemetaTestKit();
        kit.Stub.Respond(CinemetaTestKit.NorthboundSearch, 503, "");

        var info = await TitleIdentifier.IdentifyAsync(FileName, kit.Client, CancellationToken.None);

        Assert.Equal("Northbound", info?.Title);
        Assert.Null(info?.Synopsis);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Identify_without_a_file_name_is_null(string? name)
    {
        using var kit = new CinemetaTestKit();

        Assert.Null(await TitleIdentifier.IdentifyAsync(name, kit.Client, CancellationToken.None));
        Assert.Empty(kit.Stub.Requests);
    }

    [Fact]
    public async Task Resolve_says_when_the_answer_is_cinemetas()
    {
        using var kit = new CinemetaTestKit();
        kit.RespondNorthbound();

        var result = await TitleIdentifier.ResolveAsync(FileName, kit.Client, CancellationToken.None);

        Assert.True(result?.FromCinemeta);
        Assert.Equal("The Pass", result?.Info.EpisodeTitle);
        // The match comes along: its episode names give the Finished card's "Up next" name.
        Assert.Equal("The Camp", result?.Match?.EpisodeName(1, 2));
    }

    [Fact]
    public async Task Resolve_says_when_the_answer_is_the_cleaned_name()
    {
        using var kit = new CinemetaTestKit();
        kit.Stub.Respond(CinemetaTestKit.NorthboundSearch, 200, "{\"metas\":[]}");

        var result = await TitleIdentifier.ResolveAsync(FileName, kit.Client, CancellationToken.None);

        Assert.False(result?.FromCinemeta);
        Assert.Null(result?.Match);
        Assert.Equal(new TitleInfo("Northbound", null, 1, [3], null, null), result?.Info, new TitleInfoComparer());
    }

    [Fact]
    public async Task Resolve_treats_a_failure_as_the_cleaned_name()
    {
        using var kit = new CinemetaTestKit();
        kit.Stub.Respond(CinemetaTestKit.NorthboundSearch, 503, "");

        var result = await TitleIdentifier.ResolveAsync(FileName, kit.Client, CancellationToken.None);

        Assert.False(result?.FromCinemeta);
        Assert.Equal("Northbound", result?.Info.Title);
    }

    [Fact]
    public async Task Resolve_without_a_file_name_is_null()
    {
        using var kit = new CinemetaTestKit();

        Assert.Null(await TitleIdentifier.ResolveAsync(" ", kit.Client, CancellationToken.None));
        Assert.Empty(kit.Stub.Requests);
    }

    /// <summary>TitleInfo holds a list, so record equality is by reference; compare the members.</summary>
    private sealed class TitleInfoComparer : IEqualityComparer<TitleInfo?>
    {
        public bool Equals(TitleInfo? a, TitleInfo? b) =>
            a is not null && b is not null && a.Title == b.Title && a.Year == b.Year && a.Season == b.Season
            && a.Episodes.SequenceEqual(b.Episodes) && a.EpisodeTitle == b.EpisodeTitle && a.Synopsis == b.Synopsis;

        public int GetHashCode(TitleInfo? obj) => obj?.Title.GetHashCode() ?? 0;
    }
}
