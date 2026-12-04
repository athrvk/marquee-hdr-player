using Marquee.Core.Demux;
using Marquee.Core.Tracks;

namespace Marquee.Core.Tests.Tracks;

public class TrackCatalogTests
{
    [Fact]
    public void A_stream_discarded_at_open_is_not_listed_as_a_subtitle_track()
    {
        // FFmpeg's own chapter track (MP4) arrives discarded; even if it were typed as subtitles it must not be a track.
        var chapterTrack = TrackTestData.Sub(3, "eng", codec: "mov_text") with { DiscardedAtOpen = true };
        var catalog = TrackCatalog.From([TrackTestData.Aud(1, "eng"), TrackTestData.Sub(2, "eng", codec: "mov_text"), chapterTrack],
            dolbyDecoderPresent: false);

        Assert.Equal([2], catalog.Subtitles.Select(s => s.StreamIndex));
        Assert.Equal(0, catalog.UnsupportedSubtitleCount);
    }

    [Fact]
    public void A_stream_discarded_at_open_is_not_listed_as_an_audio_track_or_counted_as_unsupported()
    {
        var audio = TrackTestData.Aud(1, "eng") with { DiscardedAtOpen = true };
        var odd = TrackTestData.Sub(2, "eng", codec: "bin_data") with { DiscardedAtOpen = true };
        var catalog = TrackCatalog.From([audio, odd], dolbyDecoderPresent: false);

        Assert.Empty(catalog.Audio);
        Assert.Empty(catalog.Subtitles);
        Assert.Equal(0, catalog.UnsupportedSubtitleCount);
    }
}
