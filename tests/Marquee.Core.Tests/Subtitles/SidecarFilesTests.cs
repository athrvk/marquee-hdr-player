using Marquee.Core.Subtitles;

namespace Marquee.Core.Tests.Subtitles;

public class SidecarFilesTests
{
    private const string Video = "Northbound.S01E03.mkv";

    private static IReadOnlyList<SidecarFile> Find(params string[] names) =>
        SidecarFiles.Find(Path.Combine(Path.GetTempPath(), Video), names.Select(n => (n, 100L)));

    // The label's language name follows the display language; pin it to English like LanguageTagTests does.
    private static T InEnglish<T>(Func<T> f)
    {
        var saved = System.Globalization.CultureInfo.CurrentUICulture;
        try
        {
            System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo("en-US");
            return f();
        }
        finally { System.Globalization.CultureInfo.CurrentUICulture = saved; }
    }

    [Theory]
    [InlineData("Northbound.S01E03.srt", null, false, false, "Subtitles · file")]
    [InlineData("Northbound.S01E03.en.srt", "en", false, false, "English · file")]
    [InlineData("Northbound.S01E03.eng.forced.srt", "eng", true, false, "English (Forced) · file")]
    [InlineData("Northbound.S01E03.English.SDH.srt", "en", false, true, "English (SDH) · file")]
    [InlineData("Northbound.S01E03.en.hi.srt", "en", false, true, "English (SDH) · file")]
    [InlineData("Northbound.S01E03.hi.srt", "hi", false, false, "Hindi · file")]
    [InlineData("Northbound.S01E03.en.Director.ass", "en", false, false, "English · Director · file")]
    [InlineData("NORTHBOUND.s01e03.EN.VTT", "en", false, false, "English · file")]
    public void Matches_and_labels(string name, string? lang, bool forced, bool sdh, string label)
    {
        var f = Assert.Single(InEnglish(() => Find(name)));
        Assert.Equal(lang, f.Language);
        Assert.Equal(forced, f.IsForced);
        Assert.Equal(sdh, f.IsSdh);
        Assert.Equal(label, f.Label);
        Assert.Equal(100, f.Length);
    }

    [Fact]
    public void Non_matches_are_ignored()
    {
        Assert.Empty(Find("Northbound.S01E03.nfo", "Northbound.S01E04.srt", "Other.Show.S01E03.srt", "Northbound.S01E03.mkv"));
    }

    [Fact]
    public void A_second_language_like_tag_is_kept_as_unknown()
    {
        var f = Assert.Single(InEnglish(() => Find("Northbound.S01E03.en.fr.srt")));
        Assert.Equal("en", f.Language);
        Assert.Equal("English · fr · file", f.Label);
    }

    [Fact]
    public void Sdh_and_cc_are_flags_not_languages()
    {
        var f = Assert.Single(InEnglish(() => Find("Northbound.S01E03.cc.srt")));
        Assert.Null(f.Language);
        Assert.True(f.IsSdh);
        Assert.Equal("Subtitles (SDH) · file", f.Label);
    }

    [Theory]
    [InlineData("Northbound.S01E03.pt-BR.srt", "pt", "Portuguese")]
    [InlineData("Northbound.S01E03.pt_BR.srt", "pt", "Portuguese")]
    [InlineData("Northbound.S01E03.zh-Hans.srt", "zh", "Chinese")]
    [InlineData("Northbound.S01E03.es-419.srt", "es", "Spanish")]
    [InlineData("Northbound.S01E03.en-US.srt", "en", "English")]
    [InlineData("Northbound.S01E03.pob.srt", "pt", "Portuguese")]
    [InlineData("Northbound.S01E03.chs.srt", "zh", "Chinese")]
    [InlineData("Northbound.S01E03.cht.srt", "zh", "Chinese")]
    public void Region_and_script_tags_name_their_language(string name, string primary, string labelStart)
    {
        var f = Assert.Single(InEnglish(() => Find(name)));
        Assert.Equal(primary, Marquee.Core.Tracks.LanguageTag.Primary(f.Language));
        Assert.True(f.HasLanguageTag);
        Assert.StartsWith(labelStart, f.Label);
        Assert.EndsWith(" · file", f.Label);
    }

    [Fact]
    public void A_region_tag_keeps_the_forced_flag()
    {
        var f = Assert.Single(InEnglish(() => Find("Northbound.S01E03.pt-BR.forced.srt")));
        Assert.Equal("pt", Marquee.Core.Tracks.LanguageTag.Primary(f.Language));
        Assert.True(f.IsForced);
        Assert.EndsWith("(Forced) · file", f.Label);
    }

    [Theory]
    [InlineData("Northbound.S01E03.xq.srt", "xq")]
    [InlineData("Northbound.S01E03.qq-ZZ.srt", "qq-ZZ")]
    [InlineData("Northbound.S01E03.qqq.forced.srt", "qqq")]
    public void An_unrecognised_language_like_tag_is_a_tag_not_untagged(string name, string tag)
    {
        var f = Assert.Single(InEnglish(() => Find(name)));
        Assert.Null(f.Language);
        Assert.True(f.HasLanguageTag);
        Assert.Contains(" · " + tag, f.Label);
    }

    [Theory]
    [InlineData("Northbound.S01E03.srt", false)]
    [InlineData("Northbound.S01E03.Director.srt", false)]
    [InlineData("Northbound.S01E03.forced.srt", false)]
    [InlineData("Northbound.S01E03.cc.srt", false)]
    [InlineData("Northbound.S01E03.hi.srt", true)]
    [InlineData("Northbound.S01E03.English.srt", true)]
    [InlineData("Northbound.S01E03.eng.srt", true)]
    public void Only_language_like_tags_count_as_a_language_tag(string name, bool tagged)
    {
        var f = Assert.Single(InEnglish(() => Find(name)));
        Assert.Equal(tagged, f.HasLanguageTag);
    }

    [Fact]
    public void Files_over_5_MB_are_skipped_and_logged()
    {
        var log = new List<string>();
        var r = SidecarFiles.Find(Video, [("Northbound.S01E03.en.srt", SidecarFiles.MaxBytes), ("Northbound.S01E03.fr.srt", SidecarFiles.MaxBytes + 1)], log.Add);
        Assert.Equal("Northbound.S01E03.en.srt", Path.GetFileName(Assert.Single(r).Path));
        Assert.Single(log);
    }

    [Fact]
    public void At_most_20_files_are_kept()
    {
        var log = new List<string>();
        var names = Enumerable.Range(0, 25).Select(i => ($"Northbound.S01E03.v{i:00}.srt", 1L));
        var r = SidecarFiles.Find(Video, names, log.Add);
        Assert.Equal(SidecarFiles.MaxFiles, r.Count);
        Assert.NotEmpty(log);
    }

    [Fact]
    public void The_order_is_by_name()
    {
        var r = Find("Northbound.S01E03.fr.srt", "Northbound.S01E03.EN.srt", "Northbound.S01E03.de.srt");
        Assert.Equal(["Northbound.S01E03.de.srt", "Northbound.S01E03.EN.srt", "Northbound.S01E03.fr.srt"], r.Select(f => Path.GetFileName(f.Path)));
    }

    [Fact]
    public void Two_files_with_the_same_language_get_distinct_labels()
    {
        var files = InEnglish(() => Find("Northbound.S01E03.en.srt", "Northbound.S01E03.eng.srt", "Northbound.S01E03.fr.srt"));
        Assert.Equal(
            ["English · en.srt · file", "English · eng.srt · file", "French · file"],
            files.Select(f => f.Label));
    }

    [Fact]
    public void Labels_that_do_not_collide_are_unchanged()
    {
        var files = InEnglish(() => Find("Northbound.S01E03.en.srt", "Northbound.S01E03.fr.srt"));
        Assert.Equal(["English · file", "French · file"], files.Select(f => f.Label));
    }

    [Fact]
    public void FindOnDisk_lists_the_videos_folder()
    {
        var dir = Path.Combine(Path.GetTempPath(), "marquee-sidecar-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "Northbound.S01E03.en.srt"), "x");
            File.WriteAllText(Path.Combine(dir, "Northbound.S01E03.nfo"), "x");
            var f = Assert.Single(SidecarFiles.FindOnDisk(Path.Combine(dir, Video)));
            Assert.Equal(Path.Combine(dir, "Northbound.S01E03.en.srt"), f.Path);
            Assert.Equal(1, f.Length);
            Assert.Empty(SidecarFiles.FindOnDisk(Path.Combine(dir, "missing", Video)));
        }
        finally { Directory.Delete(dir, true); }
    }
}
