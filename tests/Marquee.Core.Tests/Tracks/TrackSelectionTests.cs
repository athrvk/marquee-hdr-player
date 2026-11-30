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
}
