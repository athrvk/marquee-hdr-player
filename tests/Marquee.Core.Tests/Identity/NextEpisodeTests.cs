using Marquee.Core.Identity;

namespace Marquee.Core.Tests.Identity;

public class NextEpisodeTests
{
    private static NextEpisodeFile? Find(string current, params string[] folder) => NextEpisode.Find(current, folder);

    [Fact]
    public void The_next_episode_in_the_season()
    {
        var next = Find("Northbound.S01E03.The.Pass.2160p.WEB-DL.mkv",
            "Northbound.S01E03.The.Pass.2160p.WEB-DL.mkv", "Northbound.S01E04.The.Ridge.2160p.WEB-DL.mkv", "Northbound.S01E02.2160p.WEB-DL.mkv");
        Assert.Equal(new NextEpisodeFile("Northbound.S01E04.The.Ridge.2160p.WEB-DL.mkv", 1, 4), next);
    }

    [Fact]
    public void The_next_seasons_first_episode_after_the_last()
    {
        var next = Find("Northbound.S01E10.mkv", "Northbound.S01E10.mkv", "Northbound.S01E09.mkv", "Northbound.S02E01.mkv", "Northbound.S02E02.mkv");
        Assert.Equal(new NextEpisodeFile("Northbound.S02E01.mkv", 2, 1), next);
    }

    [Fact]
    public void A_gap_offers_the_next_existing_episode()
    {
        var next = Find("Northbound.S01E04.mkv", "Northbound.S01E04.mkv", "Northbound.S01E06.mkv", "Northbound.S01E07.mkv");
        Assert.Equal(new NextEpisodeFile("Northbound.S01E06.mkv", 1, 6), next);
    }

    [Fact]
    public void Two_files_for_the_next_episode_offer_nothing()
    {
        Assert.Null(Find("Northbound.S01E03.mkv", "Northbound.S01E03.mkv", "Northbound.S01E04.1080p.mkv", "Northbound.S01E04.2160p.mkv"));
    }

    [Fact]
    public void Samples_are_ignored()
    {
        Assert.Null(Find("Northbound.S01E03.mkv", "Northbound.S01E03.mkv", "Northbound.S01E04.sample.mkv", "Northbound S01E05 (Sample).mkv"));
        var other = Find("Northbound.S01E03.mkv", "Northbound.S01E04.sample.mkv", "Northbound.S01E04.mkv");
        Assert.Equal("Northbound.S01E04.mkv", other?.FileName);
    }

    [Fact]
    public void Another_show_with_the_same_numbers_is_ignored()
    {
        Assert.Null(Find("Northbound.S01E03.mkv", "Northbound.S01E03.mkv", "Glass.Orchard.S01E04.mkv"));
    }

    [Fact]
    public void Different_years_are_different_shows()
    {
        Assert.Null(Find("Glass.Orchard.2021.S01E03.mkv", "Glass.Orchard.2019.S01E04.mkv"));
        Assert.NotNull(Find("Glass.Orchard.2021.S01E03.mkv", "Glass.Orchard.S01E04.mkv"));
    }

    [Fact]
    public void A_film_has_no_next()
    {
        Assert.Null(Find("Glass Orchard (2021).mkv", "Glass Orchard (2021).mkv", "Northbound.S01E01.mkv"));
    }

    [Fact]
    public void A_multi_episode_file_continues_after_its_last_episode()
    {
        var next = Find("Northbound.S01E01E02.mkv", "Northbound.S01E01E02.mkv", "Northbound.S01E02.mkv", "Northbound.S01E03.mkv");
        Assert.Equal(new NextEpisodeFile("Northbound.S01E03.mkv", 1, 3), next);
    }

    [Fact]
    public void Non_video_files_are_ignored()
    {
        Assert.Null(Find("Northbound.S01E03.mkv", "Northbound.S01E04.srt", "Northbound.S01E04.nfo"));
    }

    [Fact]
    public void The_last_episode_has_no_next()
    {
        Assert.Null(Find("Northbound.S01E04.mkv", "Northbound.S01E03.mkv", "Northbound.S01E04.mkv"));
    }

    [Fact]
    public void FindOnDisk_lists_the_folder_of_the_video()
    {
        var dir = Path.Combine(Path.GetTempPath(), "marquee-nextep-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            foreach (var n in new[] { "Northbound.S01E01.mkv", "Northbound.S01E02.mkv" }) File.WriteAllBytes(Path.Combine(dir, n), []);
            var next = NextEpisode.FindOnDisk(Path.Combine(dir, "Northbound.S01E01.mkv"));
            Assert.Equal(Path.Combine(dir, "Northbound.S01E02.mkv"), next);
            Assert.Null(NextEpisode.FindOnDisk(Path.Combine(dir, "missing", "Northbound.S01E01.mkv")));
        }
        finally { Directory.Delete(dir, true); }
    }
}
