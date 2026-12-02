using Marquee.Core.Demux;
using Marquee.Core.Tracks;
using static Marquee.Core.Tests.Tracks.TrackTestData;

namespace Marquee.Core.Tests.Tracks;

public class TrackRankingTests
{
    private static IReadOnlyList<AudioTrack> Rank(bool decoder, string user, params StreamInfo[] streams) =>
        TrackRanking.RankAudio(TrackCatalog.From(streams, decoder).Audio, user);

    [Fact]
    public void Binding_case_english_atmos_beats_six_russian_tracks()
    {
        var streams = new List<StreamInfo>
        {
            Aud(1, "rus", channels: 2, isDefault: true), Aud(2, "rus", channels: 6), Aud(3, "rus", channels: 2),
            Aud(4, "rus", channels: 6), Aud(5, "rus", channels: 2), Aud(6, "rus", channels: 6),
            Aud(7, "eng", "eac3", 6, profile: 30),
        };
        Assert.Equal(7, Rank(true, "en", streams.ToArray())[0].StreamIndex);
    }

    [Fact]
    public void Eac3_joc_beats_truehd_atmos_when_decoder_present_and_loses_when_absent()
    {
        var joc = Aud(1, "eng", "eac3", 6, profile: 30);
        var truehd = Aud(2, "eng", "truehd", 8, title: "TrueHD Atmos 7.1");
        Assert.Equal(1, Rank(true, "en", joc, truehd)[0].StreamIndex);
        Assert.Equal(2, Rank(false, "en", joc, truehd)[0].StreamIndex);
    }

    [Fact]
    public void Atmos_detection()
    {
        var cat = TrackCatalog.From([Aud(1, "eng", "eac3", 6, profile: 30), Aud(2, "fre", "truehd", 8, title: "Atmos"),
            Aud(3, "eng", "truehd", 8), Aud(4, "eng", "eac3", 6)], dolbyDecoderPresent: true);
        Assert.Equal([true, true, false, false], cat.Audio.Select(a => a.IsAtmos));
        Assert.Equal([true, false, false, false], cat.Audio.Select(a => a.PlaysObjects));
        Assert.Equal("English · Dolby Atmos", cat.Audio[0].Label);
    }

    [Fact]
    public void Commentary_by_flag_ranks_below_main()
    {
        var r = Rank(false, "en", Aud(1, "eng", channels: 8, commentary: true), Aud(2, "eng", channels: 2));
        Assert.Equal([2, 1], r.Select(a => a.StreamIndex));
    }

    [Fact]
    public void Commentary_by_title_ranks_below_main()
    {
        var r = Rank(false, "en", Aud(1, "eng", channels: 8, title: "Director's Commentary"), Aud(2, "eng", channels: 2));
        Assert.Equal([2, 1], r.Select(a => a.StreamIndex));
        Assert.EndsWith(" · Commentary", r[1].Label);
    }

    [Fact]
    public void Audio_description_by_flag_and_title_ranks_below_main()
    {
        var r = Rank(false, "en", Aud(1, "eng", channels: 8, visualImpaired: true), Aud(2, "eng", channels: 6, title: "English AD"),
            Aud(3, "eng", channels: 2));
        Assert.Equal(3, r[0].StreamIndex);
        Assert.All(r.Skip(1), a => Assert.EndsWith(" · Description", a.Label));
    }

    [Fact]
    public void Bad_audio_title_is_not_commentary()
    {
        var r = Rank(false, "en", Aud(1, "eng", channels: 2), Aud(2, "eng", channels: 8, title: "BAD Audio"));
        Assert.Equal(2, r[0].StreamIndex);
        Assert.False(r[0].IsCommentary);
    }

    [Fact]
    public void Untagged_track_is_kept_when_nothing_matches()
    {
        var r = Rank(false, "en", Aud(1, "rus", channels: 2), Aud(2, null, channels: 6));
        Assert.Equal(2, r.Count);
        Assert.Equal(2, r[0].StreamIndex);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("und")]
    public void Untagged_track_ranks_below_a_matching_track(string? untagged)
    {
        // Binding rule 1: untagged tracks don't match; they're kept only when nothing matches.
        var better = Rank(false, "en", Aud(1, untagged, "truehd", 8), Aud(2, "eng", "ac3", 6));
        Assert.Equal([2, 1], better.Select(a => a.StreamIndex));
        var commentary = Rank(false, "en", Aud(1, untagged, channels: 6), Aud(2, "eng", channels: 2, title: "Director's Commentary"));
        Assert.Equal([2, 1], commentary.Select(a => a.StreamIndex));
    }

    [Fact]
    public void Matching_language_beats_other_language_with_better_specs()
    {
        var r = Rank(false, "en", Aud(1, "rus", "truehd", 8), Aud(2, "eng", channels: 2));
        Assert.Equal(2, r[0].StreamIndex);
    }

    [Fact]
    public void Default_flag_wins_then_lowest_index()
    {
        var withDefault = Rank(false, "en", Aud(1, "eng"), Aud(2, "eng", isDefault: true), Aud(3, "eng"));
        Assert.Equal(2, withDefault[0].StreamIndex);
        var none = Rank(false, "en", Aud(5, "eng"), Aud(3, "eng"), Aud(4, "eng"));
        Assert.Equal([3, 4, 5], none.Select(a => a.StreamIndex));
    }

    // Subtitle rule

    private static SubtitleTrack? Pick(StreamInfo audio, params StreamInfo[] subs)
    {
        var cat = TrackCatalog.From(new[] { audio }.Concat(subs).ToArray(), false);
        return TrackRanking.PickSubtitle(cat.Audio[0], cat.Subtitles, "en");
    }

    [Fact]
    public void Own_language_audio_with_forced_track_picks_it() =>
        Assert.Equal(2, Pick(Aud(0, "eng"), Sub(1, "eng"), Sub(2, "eng", forced: true))?.StreamIndex);

    [Fact]
    public void Own_language_audio_with_only_regular_tracks_picks_none() =>
        Assert.Null(Pick(Aud(0, "eng"), Sub(1, "eng"), Sub(2, "eng", sdh: true)));

    [Fact]
    public void Foreign_audio_prefers_regular_over_sdh() =>
        Assert.Equal(2, Pick(Aud(0, "rus"), Sub(1, "eng", sdh: true), Sub(2, "eng"))?.StreamIndex);

    [Fact]
    public void Foreign_audio_with_only_sdh_picks_sdh() =>
        Assert.Equal(1, Pick(Aud(0, "rus"), Sub(1, "eng", sdh: true))?.StreamIndex);

    [Fact]
    public void Foreign_audio_with_only_forced_picks_none() =>
        Assert.Null(Pick(Aud(0, "rus"), Sub(1, "eng", forced: true)));

    [Fact]
    public void Untagged_audio_counts_as_own_language() =>
        Assert.Null(Pick(Aud(0, null), Sub(1, "eng")));

    [Fact]
    public void Foreign_audio_without_user_language_subtitles_picks_none() =>
        Assert.Null(Pick(Aud(0, "rus"), Sub(1, "fre"), Sub(2, "ger")));

    [Fact]
    public void Title_english_forced_without_flag_counts_as_forced()
    {
        var cat = TrackCatalog.From([Aud(0, "eng"), Sub(1, "eng", title: "English Forced")], false);
        Assert.True(cat.Subtitles[0].IsForced);
        Assert.Equal(1, TrackRanking.PickSubtitle(cat.Audio[0], cat.Subtitles, "en")?.StreamIndex);
    }

    [Theory]
    [InlineData("English SDH")]
    [InlineData("English CC")]
    [InlineData("Hearing Impaired")]
    public void Title_words_mark_sdh(string title)
    {
        var cat = TrackCatalog.From([Sub(1, "eng", title: title)], false);
        Assert.True(cat.Subtitles[0].IsSdh);
        Assert.EndsWith("(SDH)", cat.Subtitles[0].Label);
    }

    [Theory]
    [InlineData("English (Non-Forced)")]
    [InlineData("English non-forced")]
    [InlineData("English (non forced)")]
    [InlineData("NON FORCED")]
    [InlineData("Not Forced")]
    public void Negated_forced_title_is_not_forced(string title)
    {
        var cat = TrackCatalog.From([Aud(0, "eng"), Sub(1, "eng", title: title)], false);
        Assert.False(cat.Subtitles[0].IsForced, title);
        Assert.DoesNotContain("(Forced)", cat.Subtitles[0].Label);
        // G4: own-language audio keeps a full-dialogue track off.
        Assert.Null(TrackRanking.PickSubtitle(cat.Audio[0], cat.Subtitles, "en"));
    }

    [Theory]
    [InlineData("English (Non-SDH)")]
    [InlineData("non-SDH")]
    [InlineData("Non-CC")]
    [InlineData("Not Hearing Impaired")]
    public void Negated_sdh_title_is_not_sdh(string title)
    {
        var cat = TrackCatalog.From([Sub(1, "eng", title: title)], false);
        Assert.False(cat.Subtitles[0].IsSdh, title);
        Assert.DoesNotContain("(SDH)", cat.Subtitles[0].Label);
    }

    [Fact]
    public void Negation_applies_to_its_own_word_only()
    {
        var cat = TrackCatalog.From([Sub(1, "eng", title: "Forced (non-SDH)"), Sub(2, "eng", title: "SDH (Non-Forced)")], false);
        Assert.True(cat.Subtitles[0].IsForced);
        Assert.False(cat.Subtitles[0].IsSdh);
        Assert.False(cat.Subtitles[1].IsForced);
        Assert.True(cat.Subtitles[1].IsSdh);
    }

    [Theory]
    [InlineData("Non-AD")]
    [InlineData("English (non-AD)")]
    [InlineData("Non-Commentary")]
    [InlineData("Ad Stereo Mix")]
    [InlineData("Main ad mix")]
    public void Negated_or_lowercase_description_words_are_not_description(string title)
    {
        var r = Rank(false, "en", Aud(1, "eng", channels: 8, title: title), Aud(2, "eng", channels: 2));
        Assert.Equal(1, r[0].StreamIndex);
        Assert.False(r[0].IsCommentary, title);
        Assert.DoesNotContain("Description", r[0].Label);
        Assert.DoesNotContain("Commentary", r[0].Label);
    }

    [Theory]
    [InlineData("English AD")]
    [InlineData("Audio Description")]
    [InlineData("audio description")]
    public void Description_words_still_mark_description(string title)
    {
        var r = Rank(false, "en", Aud(1, "eng", channels: 8, title: title), Aud(2, "eng", channels: 2));
        Assert.Equal([2, 1], r.Select(a => a.StreamIndex));
        Assert.EndsWith(" · Description", r[1].Label);
    }

    [Fact]
    public void Picture_subtitles_are_listed_and_other_formats_counted()
    {
        var cat = TrackCatalog.From(
            [Sub(1, "eng"), Sub(2, "eng", "hdmv_pgs_subtitle"), Sub(3, "fre", "dvd_subtitle"), Sub(4, "eng", "dvb_subtitle")], false);
        Assert.Equal([1, 2, 3], cat.Subtitles.Select(s => s.StreamIndex));
        Assert.Equal([false, true, true], cat.Subtitles.Select(s => s.IsPicture));
        Assert.Equal(1, cat.UnsupportedSubtitleCount);
    }

    [Fact]
    public void TrueHD_profile_30_is_Atmos_without_a_title()
    {
        var cat = TrackCatalog.From([Aud(1, "eng", "truehd", 8, profile: 30)], dolbyDecoderPresent: true);
        Assert.Equal("English · Dolby Atmos", cat.Audio[0].Label);
        Assert.True(cat.Audio[0].IsAtmos);
        Assert.False(cat.Audio[0].PlaysObjects);
    }

    [Fact]
    public void TrueHD_without_profile_or_title_is_not_Atmos()
    {
        var cat = TrackCatalog.From([Aud(1, "eng", "truehd", 8)], dolbyDecoderPresent: true);
        Assert.False(cat.Audio[0].IsAtmos);
        Assert.Equal("English · TrueHD 7.1", cat.Audio[0].Label);
    }

    [Fact]
    public void Audio_labels_follow_the_format_table()
    {
        var cat = TrackCatalog.From([
            Aud(1, "eng", "eac3", 6), Aud(2, "eng", "ac3", 6), Aud(3, "eng", "truehd", 8), Aud(4, "eng", "dts", 6),
            Aud(5, "eng", "aac", 2), Aud(6, "eng", "flac", 2), Aud(7, "eng", "opus", 2), Aud(8, "eng", "mp3", 2)], false);
        var formats = cat.Audio.Select(a => a.Label[(a.Label.IndexOf('·') + 2)..]);
        Assert.Equal(["Dolby Digital Plus 5.1", "Dolby Digital 5.1", "TrueHD 7.1", "DTS 5.1", "AAC 2.0", "FLAC 2.0", "Opus 2.0", "mp3 2.0"],
            formats);
    }

    // ---- M6 ruling 4: subtitle files in the automatic pick ----

    private static SubtitleTrack File(int ordinal, string? lang, string? label = null, bool forced = false, bool sdh = false) =>
        TrackCatalog.FileTrack(new Marquee.Core.Subtitles.SidecarFile("x.srt", lang, forced, sdh, label ?? "Subtitles · file", 10), ordinal);

    private static SubtitleTrack? PickWithFiles(string? audioLang, IEnumerable<StreamInfo> embedded, params SubtitleTrack[] files)
    {
        var cat = TrackCatalog.From(embedded.Prepend(Aud(0, audioLang)).ToList(), false).WithFiles(files);
        return TrackRanking.PickSubtitle(cat.Audio[0], cat.Subtitles, "en");
    }

    [Fact]
    public void Foreign_audio_and_an_untagged_file_turns_the_file_on() =>
        Assert.Equal(1000, PickWithFiles("rus", [], File(0, null))?.StreamIndex);

    [Fact]
    public void Own_language_audio_and_an_English_file_stays_off() =>
        Assert.Null(PickWithFiles("eng", [], File(0, "eng")));

    [Fact]
    public void Own_language_audio_and_a_forced_English_file_picks_it() =>
        Assert.Equal(1000, PickWithFiles("eng", [], File(0, "eng", forced: true))?.StreamIndex);

    [Fact]
    public void Foreign_audio_and_an_untagged_embedded_track_stays_off() =>
        Assert.Null(PickWithFiles("rus", [Sub(1, null)]));

    [Fact]
    public void An_embedded_English_track_beats_an_English_file() =>
        Assert.Equal(1, PickWithFiles("rus", [Sub(1, "eng")], File(0, "en"))?.StreamIndex);

    [Fact]
    public void An_English_file_beats_an_English_SDH_embedded_track() =>
        Assert.Equal(1000, PickWithFiles("rus", [Sub(1, "eng", sdh: true)], File(0, "eng"))?.StreamIndex);

    [Fact]
    public void Untagged_audio_counts_as_own_language_for_files_too()
    {
        Assert.Null(PickWithFiles(null, [], File(0, "eng")));
        Assert.Equal(1000, PickWithFiles(null, [], File(0, "eng", forced: true))?.StreamIndex);
    }

    [Fact]
    public void WithFiles_puts_files_after_embedded_tracks()
    {
        var cat = TrackCatalog.From([Aud(0, "eng"), Sub(1, "eng"), Sub(2, "fre")], false).WithFiles([File(0, "eng"), File(1, null)]);
        Assert.Equal([1, 2, 1000, 1001], cat.Subtitles.Select(s => s.StreamIndex));
        Assert.Single(cat.Audio);
    }

    [Fact]
    public void FileTrack_uses_1000_plus_ordinal()
    {
        var t = File(3, "eng", "English · file", forced: true, sdh: true);
        Assert.Equal(1003, t.StreamIndex);
        Assert.Equal("English · file", t.Label);
        Assert.True(t.IsFile);
        Assert.True(t.IsForced && t.IsSdh);
        Assert.False(t.IsDefault);
    }

    [Fact]
    public void An_embedded_default_track_beats_a_file() =>
        Assert.Equal(1, PickWithFiles("rus", [Sub(1, "eng", isDefault: true)], File(0, "eng"))?.StreamIndex);

    [Fact]
    public void Own_language_audio_prefers_an_embedded_forced_track_to_a_forced_file() =>
        Assert.Equal(1, PickWithFiles("eng", [Sub(1, "eng", forced: true)], File(0, "eng", forced: true))?.StreamIndex);

    [Fact]
    public void Own_language_audio_and_an_untagged_file_stays_off() =>
        Assert.Null(PickWithFiles("eng", [], File(0, null)));

    [Fact]
    public void Own_language_audio_and_an_untagged_forced_file_picks_it() =>
        Assert.Equal(1000, PickWithFiles("eng", [], File(0, null, forced: true))?.StreamIndex);

    // Ruling 4's untagged clause applies only to a file with no language-like tag at all.

    private static SubtitleTrack FileNamed(string name)
    {
        var video = Path.Combine(Path.GetTempPath(), "Northbound.S01E03.mkv");
        var file = Assert.Single(Marquee.Core.Subtitles.SidecarFiles.Find(video, [(name, 10L)]));
        return TrackCatalog.FileTrack(file, 0);
    }

    [Theory]
    [InlineData("Northbound.S01E03.pt-BR.forced.srt")]
    [InlineData("Northbound.S01E03.zh-Hans.forced.srt")]
    [InlineData("Northbound.S01E03.pob.forced.srt")]
    [InlineData("Northbound.S01E03.xq.forced.srt")]
    [InlineData("Northbound.S01E03.qq-ZZ.forced.srt")]
    public void Own_language_audio_leaves_a_forced_file_in_another_or_unknown_language_off(string name) =>
        Assert.Null(PickWithFiles("eng", [], FileNamed(name)));

    [Theory]
    [InlineData("Northbound.S01E03.pt-BR.srt")]
    [InlineData("Northbound.S01E03.xq.srt")]
    [InlineData("Northbound.S01E03.qq-ZZ.srt")]
    public void Foreign_audio_leaves_a_file_in_another_or_unknown_language_off(string name) =>
        Assert.Null(PickWithFiles("rus", [], FileNamed(name)));

    [Theory]
    [InlineData("Northbound.S01E03.en-US.srt")]
    [InlineData("Northbound.S01E03.srt")]
    [InlineData("Northbound.S01E03.Director.srt")]
    public void Foreign_audio_turns_on_an_English_or_untagged_file(string name) =>
        Assert.Equal(1000, PickWithFiles("rus", [], FileNamed(name))?.StreamIndex);

    [Fact]
    public void FileTrack_carries_the_language_tag_flag()
    {
        Assert.True(FileNamed("Northbound.S01E03.xq.srt").HasLanguageTag);
        Assert.False(FileNamed("Northbound.S01E03.srt").HasLanguageTag);
        Assert.True(File(0, "eng").HasLanguageTag); // a known language counts even when the record's flag was left out
    }
}

