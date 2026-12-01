using Marquee.Core.Identity;

namespace Marquee.Core.Tests.Identity;

public class CinemetaCacheTests
{
    private static readonly CinemetaMatch Sample = new("tt0000002", "movie", "Glass Orchard", 2021, null, "A quiet grove.");

    [Fact]
    public void A_corrupt_cache_file_is_ignored()
    {
        using var kit = new CinemetaTestKit();
        Directory.CreateDirectory(Path.GetDirectoryName(kit.CachePath)!);
        File.WriteAllText(kit.CachePath, "{ this is not json");

        Assert.False(kit.Cache.TryGet("movie|glass orchard|2021|", out _));
        kit.Cache.PutAnswer("movie|glass orchard|2021|", Sample);
        Assert.True(kit.Cache.TryGet("movie|glass orchard|2021|", out var match));
        Assert.Equal("tt0000002", match?.Id);
    }

    [Fact]
    public void A_fresh_no_match_answer_is_a_hit_with_a_null_match()
    {
        using var kit = new CinemetaTestKit();
        kit.Cache.PutAnswer("k", null);

        Assert.True(kit.Cache.TryGet("k", out var match));
        Assert.Null(match);
    }

    [Fact]
    public void A_failure_is_a_hit_for_an_hour_then_a_miss()
    {
        using var kit = new CinemetaTestKit();
        kit.Cache.PutFailure("k");
        kit.Clock.Advance(TimeSpan.FromMinutes(59));
        Assert.True(kit.Cache.TryGet("k", out var match));
        Assert.Null(match);

        kit.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.False(kit.Cache.TryGet("k", out _));
    }

    [Fact]
    public void Expired_entries_are_dropped_on_write()
    {
        using var kit = new CinemetaTestKit();
        kit.Cache.PutFailure("old");
        kit.Clock.Advance(TimeSpan.FromHours(2));
        kit.Cache.PutAnswer("new", Sample);

        var onDisk = File.ReadAllText(kit.CachePath);
        Assert.DoesNotContain("\"old\"", onDisk);
        Assert.Contains("\"new\"", onDisk);
    }

    [Fact]
    public void An_unwritable_path_never_throws()
    {
        using var kit = new CinemetaTestKit();
        var blocker = Path.Combine(Path.GetDirectoryName(kit.CachePath)!, "blocker");
        Directory.CreateDirectory(Path.GetDirectoryName(blocker)!);
        File.WriteAllText(blocker, "x");
        var log = new List<string>();
        var cache = new CinemetaCache(Path.Combine(blocker, "cinemeta.json"), kit.Clock, log.Add);

        cache.PutAnswer("k", Sample);

        Assert.NotEmpty(log);
        Assert.True(cache.TryGet("k", out _));
    }

    [Fact]
    public void A_null_entry_in_the_cache_file_does_not_stop_saving()
    {
        using var kit = new CinemetaTestKit();
        Directory.CreateDirectory(Path.GetDirectoryName(kit.CachePath)!);
        File.WriteAllText(kit.CachePath, "{\"k\":null}");

        Assert.False(kit.Cache.TryGet("k", out _));
        kit.Cache.PutAnswer("k2", Sample);

        var fresh = new CinemetaCache(kit.CachePath, kit.Clock);
        Assert.True(fresh.TryGet("k2", out var match));
        Assert.Equal("tt0000002", match?.Id);
    }
}
