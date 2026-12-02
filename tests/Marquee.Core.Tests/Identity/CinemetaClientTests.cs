using Marquee.Core.Identity;

namespace Marquee.Core.Tests.Identity;

public class CinemetaClientTests
{
    private const string Base = CinemetaTestKit.Base;

    [Fact]
    public async Task Series_lookup_calls_search_then_meta()
    {
        using var kit = new CinemetaTestKit();
        kit.RespondNorthbound();

        var match = await kit.Client.LookupAsync(CinemetaTestKit.NorthboundS1E3);

        Assert.Equal([CinemetaTestKit.NorthboundSearch, CinemetaTestKit.NorthboundMeta], kit.Stub.Requests);
        Assert.NotNull(match);
        Assert.Equal("tt0000001", match.Id);
        Assert.Equal("series", match.Type);
        Assert.Equal("Northbound", match.Name);
        Assert.Equal(2019, match.Year);
        Assert.Equal("The Pass", match.EpisodeTitle);
        Assert.Equal("A crew crosses the range.", match.Synopsis);
    }

    [Fact]
    public async Task An_episode_overview_beats_the_series_description()
    {
        using var kit = new CinemetaTestKit();
        kit.Stub.Respond(CinemetaTestKit.NorthboundSearch, 200, CinemetaTestKit.SearchJson("tt0000001", "series", "Northbound", "2019"))
            .Respond(CinemetaTestKit.NorthboundMeta, 200,
                "{\"meta\":{\"id\":\"tt0000001\",\"type\":\"series\",\"name\":\"Northbound\",\"description\":\"Series text.\"," +
                "\"videos\":[{\"season\":1,\"episode\":3,\"name\":\"The Pass\",\"overview\":\"Snow closes the pass.\"}]}}");

        var match = await kit.Client.LookupAsync(CinemetaTestKit.NorthboundS1E3);

        Assert.Equal("Snow closes the pass.", match?.Synopsis);
    }

    [Fact]
    public async Task Movie_search_escapes_the_query()
    {
        using var kit = new CinemetaTestKit();
        kit.Stub.Respond(CinemetaTestKit.OrchardSearch, 200, CinemetaTestKit.SearchJson("tt0000002", "movie", "Glass Orchard", "2021"))
            .Respond(Base + "/meta/movie/tt0000002.json", 200, CinemetaTestKit.MovieMeta());

        var match = await kit.Client.LookupAsync(CinemetaTestKit.Movie("Glass Orchard", 2021));

        Assert.Equal([CinemetaTestKit.OrchardSearch, Base + "/meta/movie/tt0000002.json"], kit.Stub.Requests);
        Assert.Equal("A quiet grove.", match?.Synopsis);
        Assert.Null(match?.EpisodeTitle);
    }

    [Theory]
    [InlineData("Glass Orchard", "2022", 2021, true)]
    [InlineData("Glass Orchard", "2023", 2021, false)]
    [InlineData("Glass Orchards", "2021", 2021, false)]
    [InlineData("glass  orchard!", "2021", null, true)]
    [InlineData("Glass Orchard", "", 2021, true)]
    public async Task Accept_rule_needs_an_equal_title_and_a_year_within_one(string name, string releaseInfo, int? year, bool accepted)
    {
        using var kit = new CinemetaTestKit();
        kit.Stub.Respond(CinemetaTestKit.OrchardSearch, 200, CinemetaTestKit.SearchJson("tt0000002", "movie", name, releaseInfo))
            .Respond(Base + "/meta/movie/tt0000002.json", 200, CinemetaTestKit.MovieMeta());

        var match = await kit.Client.LookupAsync(CinemetaTestKit.Movie("Glass Orchard", year));

        Assert.Equal(accepted, match is not null);
    }

    [Fact]
    public async Task The_first_acceptable_result_wins_in_list_order()
    {
        using var kit = new CinemetaTestKit();
        kit.Stub.Respond(CinemetaTestKit.OrchardSearch, 200,
                "{\"metas\":[" +
                "{\"id\":\"tt0000009\",\"type\":\"movie\",\"name\":\"Glass Orchard\",\"releaseInfo\":\"1980\"}," +
                "{\"id\":\"tt0000003\",\"type\":\"movie\",\"name\":\"Glass Orchard\",\"releaseInfo\":\"2021\"}," +
                "{\"id\":\"tt0000004\",\"type\":\"movie\",\"name\":\"Glass Orchard\",\"releaseInfo\":\"2021\"}]}")
            .Respond(Base + "/meta/movie/tt0000003.json", 200, CinemetaTestKit.MovieMeta("tt0000003"));

        var match = await kit.Client.LookupAsync(CinemetaTestKit.Movie("Glass Orchard", 2021));

        Assert.Equal("tt0000003", match?.Id);
        Assert.Equal([CinemetaTestKit.OrchardSearch, Base + "/meta/movie/tt0000003.json"], kit.Stub.Requests);
    }

    [Fact]
    public async Task An_answer_is_cached_for_30_days()
    {
        using var kit = new CinemetaTestKit();
        kit.RespondNorthbound();
        await kit.Client.LookupAsync(CinemetaTestKit.NorthboundS1E3);
        Assert.Equal(2, kit.Stub.Requests.Count);

        kit.Clock.Advance(TimeSpan.FromDays(29));
        var again = await kit.Client.LookupAsync(CinemetaTestKit.NorthboundS1E3);
        Assert.Equal(2, kit.Stub.Requests.Count);
        Assert.Equal("The Pass", again?.EpisodeTitle);

        kit.Clock.Advance(TimeSpan.FromDays(1) + TimeSpan.FromSeconds(1));
        await kit.Client.LookupAsync(CinemetaTestKit.NorthboundS1E3);
        Assert.Equal(4, kit.Stub.Requests.Count);
    }

    [Fact]
    public async Task A_cached_answer_survives_a_new_client_on_the_same_file()
    {
        using var kit = new CinemetaTestKit();
        kit.RespondNorthbound();
        await kit.Client.LookupAsync(CinemetaTestKit.NorthboundS1E3);

        var second = new CinemetaClient(new CinemetaCache(kit.CachePath, kit.Clock), kit.Clock, kit.Stub);
        var match = await second.LookupAsync(CinemetaTestKit.NorthboundS1E3);

        Assert.Equal(2, kit.Stub.Requests.Count);
        Assert.Equal("The Pass", match?.EpisodeTitle);
    }

    [Fact]
    public async Task A_no_match_answer_is_cached_too()
    {
        using var kit = new CinemetaTestKit();
        kit.Stub.Respond(CinemetaTestKit.OrchardSearch, 200, "{\"metas\":[]}");

        Assert.Null(await kit.Client.LookupAsync(CinemetaTestKit.Movie("Glass Orchard", null)));
        kit.Clock.Advance(TimeSpan.FromDays(29));
        Assert.Null(await kit.Client.LookupAsync(CinemetaTestKit.Movie("Glass Orchard", null)));

        Assert.Equal([CinemetaTestKit.OrchardSearch], kit.Stub.Requests);
    }

    [Fact]
    public async Task A_failure_is_cached_for_one_hour()
    {
        using var kit = new CinemetaTestKit();
        kit.Stub.Respond(CinemetaTestKit.OrchardSearch, 503, "");

        Assert.Null(await kit.Client.LookupAsync(CinemetaTestKit.Movie("Glass Orchard", null)));
        Assert.Single(kit.Stub.Requests);

        kit.Clock.Advance(TimeSpan.FromMinutes(59));
        Assert.Null(await kit.Client.LookupAsync(CinemetaTestKit.Movie("Glass Orchard", null)));
        Assert.Single(kit.Stub.Requests);

        kit.Clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Null(await kit.Client.LookupAsync(CinemetaTestKit.Movie("Glass Orchard", null)));
        Assert.Equal(2, kit.Stub.Requests.Count);
    }

    [Fact]
    public async Task A_timeout_is_a_failure_and_never_throws()
    {
        using var kit = new CinemetaTestKit();
        kit.Stub.Hang(CinemetaTestKit.OrchardSearch);

        var lookup = kit.Client.LookupAsync(CinemetaTestKit.Movie("Glass Orchard", null));
        await kit.Stub.Entered.WaitAsync(CinemetaTestKit.HangGuard);
        kit.Clock.Advance(CinemetaClient.RequestTimeout);
        var match = await lookup.WaitAsync(CinemetaTestKit.HangGuard);

        Assert.Null(match);
        Assert.Contains(kit.Log, l => l.StartsWith("cinemeta lookup failed", StringComparison.Ordinal));

        // The failure is cached, so the next lookup does not hang on the network again.
        Assert.Null(await kit.Client.LookupAsync(CinemetaTestKit.Movie("Glass Orchard", null)));
        Assert.Single(kit.Stub.Requests);
    }

    [Fact]
    public async Task A_caller_cancel_gives_null_and_is_not_cached_as_a_failure()
    {
        using var kit = new CinemetaTestKit();
        kit.Stub.Hang(CinemetaTestKit.OrchardSearch);
        using var cts = new CancellationTokenSource();

        var lookup = kit.Client.LookupAsync(CinemetaTestKit.Movie("Glass Orchard", null), cts.Token);
        await kit.Stub.Entered.WaitAsync(CinemetaTestKit.HangGuard);
        cts.Cancel();

        Assert.Null(await lookup.WaitAsync(CinemetaTestKit.HangGuard));
        Assert.False(kit.Cache.TryGet(CinemetaClient.CacheKey(CinemetaTestKit.Movie("Glass Orchard", null)), out _));
    }

    [Theory]
    [InlineData("<html>")]
    [InlineData("{}")]
    [InlineData("{\"metas\":7}")]
    [InlineData("{\"metas\":[{\"name\":5}]}")]
    public async Task Garbage_answers_give_null(string body)
    {
        using var kit = new CinemetaTestKit();
        kit.Stub.Respond(CinemetaTestKit.OrchardSearch, 200, body);

        Assert.Null(await kit.Client.LookupAsync(CinemetaTestKit.Movie("Glass Orchard", null)));
    }

    [Fact]
    public async Task Garbage_meta_gives_null()
    {
        using var kit = new CinemetaTestKit();
        kit.Stub.Respond(CinemetaTestKit.OrchardSearch, 200, CinemetaTestKit.SearchJson("tt0000002", "movie", "Glass Orchard", "2021"))
            .Respond(Base + "/meta/movie/tt0000002.json", 200, "{\"meta\":[]}");

        Assert.Null(await kit.Client.LookupAsync(CinemetaTestKit.Movie("Glass Orchard", 2021)));
    }

    [Theory]
    [InlineData("Glass Orchard", "glass orchard")]
    [InlineData("  Glass   Orchard! ", "glass orchard")]
    [InlineData("Crème Brûlée", "creme brulee")]
    [InlineData("Salt & Pepper", "salt and pepper")]
    [InlineData("Mr. Nobody: Part 2", "mr nobody part 2")]
    [InlineData("Ørsted & Co", "ørsted and co")]
    public void Normalize_folds_case_accents_and_symbols(string title, string expected)
    {
        Assert.Equal(expected, CinemetaClient.Normalize(title));
    }

    [Fact]
    public void The_cache_key_has_type_title_year_and_episode()
    {
        Assert.Equal("series|northbound||S1E3", CinemetaClient.CacheKey(CinemetaTestKit.NorthboundS1E3));
        Assert.Equal("movie|glass orchard|2021|", CinemetaClient.CacheKey(CinemetaTestKit.Movie("Glass Orchard", 2021)));
    }

    [Fact]
    public async Task A_title_with_no_letters_is_not_looked_up()
    {
        using var kit = new CinemetaTestKit();

        var match = await kit.Client.LookupAsync(CinemetaTestKit.Movie("!!!", 2021));

        Assert.Null(match);
        Assert.Empty(kit.Stub.Requests);
        Assert.False(File.Exists(kit.CachePath));
    }

    [Theory]
    [InlineData("Северный путь", "северныи путь")]
    [InlineData("  Северный,  путь! ", "северныи путь")]
    [InlineData("北方 2", "北方 2")]
    public void Normalize_keeps_letters_and_digits_of_any_script(string title, string expected)
    {
        Assert.Equal(expected, CinemetaClient.Normalize(title));
    }

    [Fact]
    public void The_cache_key_for_a_non_latin_title_is_not_empty()
    {
        Assert.Equal("movie|северныи путь|2021|", CinemetaClient.CacheKey(CinemetaTestKit.Movie("Северный путь", 2021)));
    }

    private const string CyrillicSearch = Base + "/catalog/series/top/search=%D0%A1%D0%B5%D0%B2%D0%B5%D1%80%D0%BD%D1%8B%D0%B9%20%D0%BF%D1%83%D1%82%D1%8C.json";
    private static readonly ReleaseInfo CyrillicS1E3 = new("Северный путь", 2019, 1, [3], []);

    [Fact]
    public async Task A_non_latin_title_with_one_search_result_is_matched()
    {
        using var kit = new CinemetaTestKit();
        kit.Stub.Respond(CyrillicSearch, 200, CinemetaTestKit.SearchJson("tt0000001", "series", "Northbound", "2019–2022"))
            .Respond(CinemetaTestKit.NorthboundMeta, 200, CinemetaTestKit.SeriesMeta());

        var match = await kit.Client.LookupAsync(CyrillicS1E3);

        Assert.Equal([CyrillicSearch, CinemetaTestKit.NorthboundMeta], kit.Stub.Requests);
        Assert.Equal("Northbound", match?.Name);
        Assert.Equal("The Pass", match?.EpisodeTitle);
        Assert.Equal("A crew crosses the range.", match?.Synopsis);
    }

    [Fact]
    public async Task A_non_latin_title_with_several_results_is_not_matched()
    {
        using var kit = new CinemetaTestKit();
        kit.Stub.Respond(CyrillicSearch, 200,
            "{\"metas\":[{\"id\":\"tt0000001\",\"type\":\"series\",\"name\":\"Northbound\",\"releaseInfo\":\"2019\"}," +
            "{\"id\":\"tt0000005\",\"type\":\"series\",\"name\":\"Southbound\",\"releaseInfo\":\"2019\"}]}");

        Assert.Null(await kit.Client.LookupAsync(CyrillicS1E3));
        Assert.Equal([CyrillicSearch], kit.Stub.Requests);
    }

    [Fact]
    public async Task A_non_latin_title_whose_single_result_has_the_wrong_year_is_not_matched()
    {
        using var kit = new CinemetaTestKit();
        kit.Stub.Respond(CyrillicSearch, 200, CinemetaTestKit.SearchJson("tt0000001", "series", "Northbound", "2012"));

        Assert.Null(await kit.Client.LookupAsync(CyrillicS1E3));
        Assert.Equal([CyrillicSearch], kit.Stub.Requests);
    }

    [Fact]
    public async Task A_latin_title_never_uses_the_single_result_rule()
    {
        using var kit = new CinemetaTestKit();
        kit.Stub.Respond(CinemetaTestKit.OrchardSearch, 200, CinemetaTestKit.SearchJson("tt0000002", "movie", "Something Else", "2021"));

        Assert.Null(await kit.Client.LookupAsync(CinemetaTestKit.Movie("Glass Orchard", 2021)));
    }

    [Fact]
    public async Task A_digit_only_title_never_uses_the_single_result_rule()
    {
        using var kit = new CinemetaTestKit();
        var search = Base + "/catalog/movie/top/search=1917.json";
        kit.Stub.Respond(search, 200, CinemetaTestKit.SearchJson("tt0000002", "movie", "Something Else", "2021"));

        Assert.Null(await kit.Client.LookupAsync(CinemetaTestKit.Movie("1917", null)));
        Assert.Equal([search], kit.Stub.Requests);
    }

    [Fact]
    public async Task A_mixed_script_title_with_one_wrong_result_is_not_matched()
    {
        using var kit = new CinemetaTestKit();
        var search = Base + "/catalog/movie/top/search=" + Uri.EscapeDataString("Северный Express") + ".json";
        kit.Stub.Respond(search, 200, CinemetaTestKit.SearchJson("tt0000002", "movie", "Something Else", "2021"));

        Assert.Null(await kit.Client.LookupAsync(CinemetaTestKit.Movie("Северный Express", 2021)));
        Assert.Equal([search], kit.Stub.Requests);
    }

    [Fact]
    public async Task A_name_equal_candidate_among_several_wins_for_a_non_latin_title()
    {
        using var kit = new CinemetaTestKit();
        var search = Base + "/catalog/movie/top/search=" + Uri.EscapeDataString("Северный путь") + ".json";
        kit.Stub.Respond(search, 200,
                "{\"metas\":[{\"id\":\"tt0000005\",\"type\":\"movie\",\"name\":\"Southbound\",\"releaseInfo\":\"2021\"}," +
                "{\"id\":\"tt0000006\",\"type\":\"movie\",\"name\":\"Северный путь\",\"releaseInfo\":\"2021\"}]}")
            .Respond(Base + "/meta/movie/tt0000006.json", 200, CinemetaTestKit.MovieMeta("tt0000006"));

        var match = await kit.Client.LookupAsync(CinemetaTestKit.Movie("Северный путь", 2021));

        Assert.Equal("tt0000006", match?.Id);
    }

    [Fact]
    public async Task A_non_latin_title_with_one_result_and_no_release_year_is_matched()
    {
        using var kit = new CinemetaTestKit();
        var release = new ReleaseInfo("Северный путь", null, 1, [3], []);
        kit.Stub.Respond(CyrillicSearch, 200, CinemetaTestKit.SearchJson("tt0000001", "series", "Northbound", "2012"))
            .Respond(CinemetaTestKit.NorthboundMeta, 200, CinemetaTestKit.SeriesMeta());

        var match = await kit.Client.LookupAsync(release);

        Assert.Equal("Northbound", match?.Name);
    }

    [Fact]
    public async Task A_rejection_of_a_non_latin_title_is_cached()
    {
        using var kit = new CinemetaTestKit();
        kit.Stub.Respond(CyrillicSearch, 200, CinemetaTestKit.SearchJson("tt0000001", "series", "Northbound", "2012"));

        Assert.Null(await kit.Client.LookupAsync(CyrillicS1E3));
        Assert.Null(await kit.Client.LookupAsync(CyrillicS1E3));

        Assert.Equal([CyrillicSearch], kit.Stub.Requests);
    }

    [Fact]
    public async Task A_candidate_whose_name_normalizes_to_nothing_is_never_accepted()
    {
        using var kit = new CinemetaTestKit();
        kit.Stub.Respond(CinemetaTestKit.OrchardSearch, 200,
                "{\"metas\":[{\"id\":\"tt0000007\",\"type\":\"movie\",\"name\":\"!!!\",\"releaseInfo\":\"2021\"}," +
                "{\"id\":\"tt0000002\",\"type\":\"movie\",\"name\":\"Glass Orchard\",\"releaseInfo\":\"2021\"}]}")
            .Respond(Base + "/meta/movie/tt0000002.json", 200, CinemetaTestKit.MovieMeta());

        var match = await kit.Client.LookupAsync(CinemetaTestKit.Movie("Glass Orchard", 2021));

        Assert.Equal("tt0000002", match?.Id);
        Assert.DoesNotContain(Base + "/meta/movie/tt0000007.json", kit.Stub.Requests);
    }

    [Fact]
    public async Task Two_episodes_of_one_show_are_cached_separately()
    {
        using var kit = new CinemetaTestKit();
        kit.RespondNorthbound();
        var s1e4 = new ReleaseInfo("Northbound", null, 1, [4], []);
        kit.Stub.Respond(CinemetaTestKit.NorthboundMeta, 200,
            "{\"meta\":{\"id\":\"tt0000001\",\"type\":\"series\",\"name\":\"Northbound\",\"videos\":[" +
            "{\"season\":1,\"episode\":3,\"name\":\"The Pass\"},{\"season\":1,\"episode\":4,\"name\":\"The Ridge\"}]}}");

        var third = await kit.Client.LookupAsync(CinemetaTestKit.NorthboundS1E3);
        Assert.Equal(2, kit.Stub.Requests.Count);
        var fourth = await kit.Client.LookupAsync(s1e4);

        Assert.Equal(4, kit.Stub.Requests.Count);
        Assert.Equal("The Pass", third?.EpisodeTitle);
        Assert.Equal("The Ridge", fourth?.EpisodeTitle);
    }

    private const string ThreeEpisodeMeta =
        "{\"meta\":{\"id\":\"tt0000001\",\"type\":\"series\",\"name\":\"Northbound\",\"videos\":[" +
        "{\"season\":1,\"episode\":1,\"name\":\"The Camp\"},{\"season\":1,\"episode\":2,\"name\":\"The Map\"}," +
        "{\"season\":1,\"episode\":3},{\"season\":2,\"episode\":1,\"name\":\"The Thaw\"}]}}";

    [Fact]
    public async Task A_series_match_keeps_every_episode_name()
    {
        using var kit = new CinemetaTestKit();
        kit.Stub.Respond(CinemetaTestKit.NorthboundSearch, 200, CinemetaTestKit.SearchJson("tt0000001", "series", "Northbound", "2019"))
            .Respond(CinemetaTestKit.NorthboundMeta, 200, ThreeEpisodeMeta);

        var match = await kit.Client.LookupAsync(CinemetaTestKit.NorthboundS1E3);

        Assert.NotNull(match);
        Assert.Equal("The Map", match.EpisodeName(1, 2));
        Assert.Equal("The Thaw", match.EpisodeName(2, 1));
        Assert.Null(match.EpisodeName(1, 3));
        Assert.Null(match.EpisodeName(9, 9));
    }

    [Fact]
    public async Task A_film_match_has_no_episode_names()
    {
        using var kit = new CinemetaTestKit();
        kit.Stub.Respond(CinemetaTestKit.OrchardSearch, 200, CinemetaTestKit.SearchJson("tt0000002", "movie", "Glass Orchard", "2021"))
            .Respond(Base + "/meta/movie/tt0000002.json", 200, CinemetaTestKit.MovieMeta());

        var match = await kit.Client.LookupAsync(CinemetaTestKit.Movie("Glass Orchard", 2021));

        Assert.NotNull(match);
        Assert.Null(match.EpisodeNames);
        Assert.Null(match.EpisodeName(1, 1));
    }
}
