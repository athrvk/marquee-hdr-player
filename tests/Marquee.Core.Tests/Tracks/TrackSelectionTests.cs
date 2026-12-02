using Marquee.Core.Tracks;
using static Marquee.Core.Tests.Tracks.TrackTestData;

namespace Marquee.Core.Tests.Tracks;

public class TrackSelectionTests
{
    [Fact]
    public void Subtitles_follow_audio_until_an_explicit_pick_then_stick()
    {
        var cat = TrackCatalog.From([Aud(1, "eng"), Aud(2, "rus"), Sub(3, "eng"), Sub(4, "eng", sdh: true)], false);
        var eng = cat.Audio[0];
        var rus = cat.Audio[1];
        var sel = new TrackSelection(cat, "en", eng);

        Assert.Null(sel.Subtitle);
        Assert.False(sel.SubtitleExplicit);

        Assert.Equal(3, sel.PickAudio(rus)?.StreamIndex);
        Assert.Equal(3, sel.Subtitle?.StreamIndex);

        sel.PickSubtitle(null);
        Assert.True(sel.SubtitleExplicit);
        Assert.Null(sel.PickAudio(eng));
        Assert.Null(sel.PickAudio(rus));
        Assert.Null(sel.Subtitle);
        Assert.Equal(rus, sel.Audio);
    }

    [Fact]
    public void Explicit_track_pick_sticks_across_audio_switches()
    {
        var cat = TrackCatalog.From([Aud(1, "eng"), Aud(2, "rus"), Sub(3, "eng"), Sub(4, "fre")], false);
        var sel = new TrackSelection(cat, "en", cat.Audio[0]);
        sel.PickSubtitle(cat.Subtitles[1]);
        sel.PickAudio(cat.Audio[1]);
        Assert.Equal(4, sel.Subtitle?.StreamIndex);
    }

    // ---- Restoring a carried choice (Retry): matched by stream index against the new catalog ----

    [Fact]
    public void Restored_selection_keeps_an_explicit_off()
    {
        // Russian audio: the rule would turn English subtitles on; the user had turned them off.
        var old = TrackCatalog.From([Aud(1, "eng"), Aud(2, "rus"), Sub(3, "eng")], false);
        var cat = TrackCatalog.From([Aud(1, "eng"), Aud(2, "rus"), Sub(3, "eng")], false);
        var sel = new TrackSelection(cat, "en", old.Audio[1], null, subtitleExplicit: true);

        Assert.Same(cat.Audio[1], sel.Audio); // the new catalog's track, by stream index
        Assert.Null(sel.Subtitle);
        Assert.True(sel.SubtitleExplicit);
        Assert.Null(sel.PickAudio(cat.Audio[1])); // still sticks through an audio switch
    }

    [Fact]
    public void Restored_selection_keeps_an_explicit_track_and_the_rule_when_not_explicit()
    {
        var old = TrackCatalog.From([Aud(1, "eng"), Aud(2, "rus"), Sub(3, "eng"), Sub(4, "fre")], false);
        var cat = TrackCatalog.From([Aud(1, "eng"), Aud(2, "rus"), Sub(3, "eng"), Sub(4, "fre")], false);

        var picked = new TrackSelection(cat, "en", old.Audio[0], old.Subtitles[1], subtitleExplicit: true);
        Assert.Same(cat.Subtitles[1], picked.Subtitle);
        Assert.True(picked.SubtitleExplicit);
        Assert.Same(cat.Subtitles[1], picked.LastSubtitle);

        // Not explicit: the rule for the restored audio (Russian audio, English subtitles), whatever was passed.
        var rule = new TrackSelection(cat, "en", old.Audio[1], old.Subtitles[1], subtitleExplicit: false);
        Assert.Equal(3, rule.Subtitle?.StreamIndex);
        Assert.False(rule.SubtitleExplicit);
    }

    [Fact]
    public void Restored_tracks_missing_from_the_new_catalog_fall_back_to_the_rule()
    {
        var old = TrackCatalog.From([Aud(1, "eng"), Aud(2, "rus"), Aud(5, "rus", channels: 2), Sub(3, "eng"), Sub(4, "fre")], false);
        // The new open lost audio 5 and subtitle 4 (their decoders failed, say).
        var cat = TrackCatalog.From([Aud(1, "eng"), Aud(2, "rus"), Sub(3, "eng")], false);

        var sel = new TrackSelection(cat, "en", old.Audio.Single(a => a.StreamIndex == 5), old.Subtitles[1], subtitleExplicit: true);

        Assert.Equal(1, sel.Audio?.StreamIndex); // the ranked pick
        Assert.Null(sel.Subtitle); // the rule for English audio: off
        Assert.False(sel.SubtitleExplicit);
    }

    [Fact]
    public void A_text_track_is_picked_before_a_picture_track_of_equal_rank()
    {
        const string pgs = "hdmv_pgs_subtitle";
        var foreign = TrackCatalog.From([Aud(1, "rus"), Sub(2, "eng", pgs), Sub(5, "eng")], false);
        Assert.Equal(5, new TrackSelection(foreign, "en", foreign.Audio[0]).Subtitle?.StreamIndex);

        var own = TrackCatalog.From([Aud(1, "eng"), Sub(2, "eng", pgs, forced: true), Sub(5, "eng", forced: true)], false);
        Assert.Equal(5, new TrackSelection(own, "en", own.Audio[0]).Subtitle?.StreamIndex);
    }

    [Fact]
    public void A_regular_picture_track_beats_an_sdh_text_track()
    {
        var cat = TrackCatalog.From([Aud(1, "rus"), Sub(2, "eng", sdh: true), Sub(3, "eng", "hdmv_pgs_subtitle")], false);
        Assert.Equal(3, new TrackSelection(cat, "en", cat.Audio[0]).Subtitle?.StreamIndex);
    }

    [Fact]
    public void Norwegian_subtitles_match_a_Norwegian_user_in_any_code()
    {
        var cat = TrackCatalog.From([Aud(1, "rus"), Sub(2, "nob")], false);
        Assert.Equal(2, new TrackSelection(cat, "no", cat.Audio[0]).Subtitle?.StreamIndex);
    }

    [Fact]
    public void Initial_subtitle_comes_from_the_rule()
    {
        var cat = TrackCatalog.From([Aud(1, "rus"), Sub(2, "eng")], false);
        Assert.Equal(2, new TrackSelection(cat, "en", cat.Audio[0]).Subtitle?.StreamIndex);
    }

    [Fact]
    public void Colliding_labels_with_different_titles_get_the_titles()
    {
        var cat = TrackCatalog.From([Aud(1, "eng", title: "Main"), Aud(2, "eng", title: "Alt")], false);
        Assert.Equal(["English · Dolby Digital 5.1 · Main", "English · Dolby Digital 5.1 · Alt"], cat.Audio.Select(a => a.Label));
    }

    [Fact]
    public void Colliding_labels_with_same_titles_get_numbers_in_stream_order()
    {
        var cat = TrackCatalog.From([Aud(4, "eng"), Aud(2, "eng"), Aud(3, "fre")], false);
        Assert.Equal(["English · Dolby Digital 5.1 · #1", "French · Dolby Digital 5.1", "English · Dolby Digital 5.1 · #2"],
            cat.Audio.Select(a => a.Label));
    }

    [Fact]
    public void Colliding_subtitle_labels_are_disambiguated()
    {
        var cat = TrackCatalog.From([Sub(1, "eng", title: "A"), Sub(2, "eng", title: "B")], false);
        Assert.Equal(["English · A", "English · B"], cat.Subtitles.Select(s => s.Label));
    }

    [Fact]
    public void LastSubtitle_survives_an_off_pick_and_follows_rule_and_picks()
    {
        var cat = TrackCatalog.From([Aud(1, "fra"), Sub(2, "eng"), Sub(3, "fra")], false);
        var sel = new TrackSelection(cat, "en", cat.Audio[0]);
        Assert.Equal(2, sel.LastSubtitle?.StreamIndex);
        sel.PickSubtitle(cat.Subtitles[1]);
        Assert.Equal(3, sel.LastSubtitle?.StreamIndex);
        sel.PickSubtitle(null);
        Assert.Null(sel.Subtitle);
        Assert.Equal(3, sel.LastSubtitle?.StreamIndex);
    }
}
