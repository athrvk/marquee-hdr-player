using System.Collections.Concurrent;
using Marquee.Core.Audio;
using Marquee.Core.Demux;
using Marquee.Core.IO;
using Marquee.Core.Playback;
using Marquee.Core.Subtitles;
using Marquee.Core.Tests.Fixtures;
using Marquee.Core.Tests.IO;

namespace Marquee.Core.Tests.Playback;

/// <summary>
/// Text subtitle cues out of the engine: every text subtitle stream goes through a pump sink lane to its decoder, and comes
/// out as plain-text <see cref="SubtitleCue"/>s on <see cref="MarqueeSource.SubtitleCueReady"/>. Every check is on content
/// (cue text and media timestamps), never on wall time; every wait is a condition or signal under the hang guard.
/// <see cref="SyntheticClips.MultiLanguageMkv"/>: video 0, audio 1-4, subtitles 5 eng SRT, 6 eng SRT SDH, 7 eng ASS forced,
/// 8 rus SRT, each with 3 cues (<see cref="SyntheticClips.MultiLanguageCues"/>).
/// </summary>
public class SubtitleCueTests
{
    private const int FirstSubtitle = 5;

    /// <summary>One timestamp tick of the fixtures' subtitle tracks (Matroska's and this MP4's: 1 ms).</summary>
    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(1);

    /// <summary>No Dolby decoder: the E-AC-3 pick is decoded to PCM, so the run is the same on every machine.</summary>
    private static readonly PlaybackEnvironment NoDolby = new(false, false, "en");

    private static MarqueeSource Open(string path) =>
        GuardedOpen.Open(new FileByteSource(path), NoDolby, s => new PcmDecoder(s));

    /// <summary>The cues a source raises, collected from before playback starts (cues raised before are replayed).</summary>
    private sealed class Cues
    {
        private readonly MarqueeSource _source;
        private readonly ConcurrentQueue<SubtitleCue> _raised = new();
        private readonly ConcurrentQueue<MarqueeSource.DecodedCue> _decoded = new();
        private int _pumpEnds;

        /// <param name="onDecoded">Also called with each decoded cue, on the pump thread, right after it was raised or dropped.</param>
        public Cues(MarqueeSource source, Action<MarqueeSource.DecodedCue>? onDecoded = null)
        {
            _source = source;
            source.SubtitleCueDecoded = d =>
            {
                _decoded.Enqueue(d);
                onDecoded?.Invoke(d);
            };
            source.Ended += (reason, _) =>
            {
                if (reason == EndReason.EndOfMedia) Interlocked.Increment(ref _pumpEnds);
            };
            source.SubtitleCueReady += _raised.Enqueue;
        }

        public SubtitleCue[] Raised => _raised.ToArray();
        public MarqueeSource.DecodedCue[] Decoded => _decoded.ToArray();

        /// <summary>
        /// How often the pump read the media to its end (every packet read, every sink fed), as seen by the Ended event. The
        /// source opens (and its pump reads ahead) before this subscribes, and Ended isn't replayed: a short clip's first end
        /// can come before the subscription. <see cref="ReachedEnd"/> also counts that one.
        /// </summary>
        public int PumpEnds => Volatile.Read(ref _pumpEnds);

        /// <summary>
        /// The pump has read the media to its end, seen either way: the Ended event, or <see cref="MarqueeSource.EndedWith"/>
        /// (the app's pattern for an end before the subscription; the pump records it before it raises Ended). An "or", never
        /// a sum: an end raised just as this subscribed can be seen both ways.
        /// </summary>
        public bool ReachedEnd => PumpEnds >= 1 || _source.EndedWith == EndReason.EndOfMedia;

        public SubtitleCue[] Of(int stream) => Raised.Where(c => c.StreamIndex == stream).OrderBy(c => c.Start).ToArray();

        public override string ToString() =>
            $"pump ends={PumpEnds} endedWith={_source.EndedWith?.ToString() ?? "none"} raised=[{string.Join(" | ", Raised.Select(Describe))}] " +
            $"decoded={Decoded.Length} duplicates={Decoded.Count(d => d.Duplicate)}";

        private static string Describe(SubtitleCue c) =>
            $"{c.StreamIndex}@{c.Start}+{c.Duration} " +
            (c.PictureId is { } id ? $"{(c.IsClear ? "clear" : "pic")}{id}{(c.OpenEnded ? " open" : "")}" : $"'{c.Text}'");
    }

    private static void AssertCues(
        IReadOnlyList<(TimeSpan Start, TimeSpan End, string Text)> expected, SubtitleCue[] actual, string what)
    {
        Assert.True(expected.Count == actual.Length, $"{what}: {actual.Length} cues, expected {expected.Count}: " +
            string.Join(" | ", actual.Select(c => $"{c.Start}+{c.Duration} '{c.Text}'")));
        for (int i = 0; i < expected.Count; i++)
        {
            var (start, end, text) = expected[i];
            var cue = actual[i];
            Assert.Equal(text, cue.Text);
            Assert.True((cue.Start - start).Duration() <= Tick, $"{what} cue {i} '{cue.Text}' starts at {cue.Start}, expected {start}");
            Assert.True((cue.Duration - (end - start)).Duration() <= Tick,
                $"{what} cue {i} '{cue.Text}' lasts {cue.Duration}, expected {end - start}");
        }
    }

    [Trait("Category", "Playback")]
    [FfmpegFact]
    public async Task Every_text_track_of_a_multi_language_mkv_yields_exactly_its_cues()
    {
        using var source = Open(SyntheticClips.MultiLanguageMkv());
        Assert.Equal([5, 6, 7, 8], source.Tracks.Subtitles.Select(s => s.StreamIndex).ToArray());
        var cues = new Cues(source);

        var result = await MarqueeSourceTests.PlayAsync(source);

        MarqueeSourceTests.AssertPlayedToEnd(source, result);
        await Guard.WaitUntilAsync(() => cues.ReachedEnd, $"the pump reading to the end: {cues}");
        for (int ordinal = 0; ordinal < 4; ordinal++)
            AssertCues(SyntheticClips.MultiLanguageCues(ordinal), cues.Of(FirstSubtitle + ordinal), $"track {FirstSubtitle + ordinal}");
        Assert.Equal("Forced one\nsecond line", cues.Of(7)[0].Text); // the ASS track, in plain form
        Assert.Equal(12, cues.Raised.Length);
        // The 0-based timeline: Matroska starts at 0, so the shift is nothing here, and the cues sit where the fixture put them.
        Assert.Equal(TimeSpan.Zero, source.StartPosition);
    }

    [Trait("Category", "Playback")]
    [FfmpegFact]
    public async Task A_mov_text_track_yields_its_three_cues_and_no_empty_gap_samples()
    {
        using var source = Open(SyntheticClips.H264MovTextMp4());
        var track = Assert.Single(source.Tracks.Subtitles);
        var cues = new Cues(source);
        var length = TimeSpan.FromSeconds(6);

        var result = await MarqueeSourceTests.PlayAsync(source, length);

        MarqueeSourceTests.AssertPlayedToEnd(source, result, length);
        await Guard.WaitUntilAsync(() => cues.ReachedEnd, $"the pump reading to the end: {cues}");
        var expected = SyntheticClips.MultiLanguageCues(0)
            .Select(c => (c.Start - source.StartPosition, c.End - source.StartPosition, c.Text)).ToList();
        AssertCues(expected, cues.Of(track.StreamIndex), "mov_text");
    }

    [Trait("Category", "Playback")]
    [FfmpegFact]
    public async Task Seeking_back_to_the_start_after_the_end_raises_no_cue_twice()
    {
        using var source = Open(SyntheticClips.MultiLanguageMkv());
        var cues = new Cues(source);
        var landed = new TaskCompletionSource<TimeSpan>(TaskCreationOptions.RunContinuationsAsynchronously);
        source.SeekLanded += (_, actual, _) => landed.TrySetResult(actual);

        var result = await MarqueeSourceTests.PlayAsync(source, whilePlaying: async session =>
        {
            await Guard.WaitUntilAsync(() => cues.ReachedEnd, $"the pump reading to the end: {cues}");
            Assert.Equal(12, cues.Raised.Length); // all of them, before the seek
            session.Position = TimeSpan.Zero;
            // A no-op while playing. Had the media already ended (the pump is at the end before playback is), the player
            // would hold the seek until Play: this makes the seek happen either way, so nothing races the clip's end.
            session.MediaPlayer.Play();
            Assert.Equal(TimeSpan.Zero, await Guard.ResultAsync(landed.Task, "the seek back to 0 landing"));
            // The seek cleared the source's end (before it landed), so an end recorded now is the run after the seek, however
            // the first end was observed. (A count of Ended events could also be met by the first end's late event.)
            await Guard.WaitUntilAsync(() => source.EndedWith == EndReason.EndOfMedia, $"the pump reading to the end again: {cues}");
        });

        Assert.True(result.Failure is null, result.ToString());
        Assert.Equal(12, cues.Raised.Length);
        Assert.Equal(12, cues.Raised.Distinct().Count());
        for (int ordinal = 0; ordinal < 4; ordinal++)
            AssertCues(SyntheticClips.MultiLanguageCues(ordinal), cues.Of(FirstSubtitle + ordinal), $"track {FirstSubtitle + ordinal}");
        // Not vacuous: the seek re-read every cue (the decoders were flushed, not left mute), and each was dropped as already raised.
        var again = cues.Decoded.Where(d => d.Generation > 0).ToArray();
        Assert.Equal(12, again.Length);
        Assert.All(again, d => Assert.True(d.Duplicate, $"cue {d.Cue} after the seek was not a duplicate"));
    }

    // ---- Picture subtitles (M8) ----

    /// <summary><see cref="SyntheticClips.PicturePgsMkv"/> and its VobSub copy: video 0, audio 1, picture tracks 2 (A) and 3 (B).</summary>
    private const int PictureA = 2, PictureB = 3;

    private static (int X, int Y, int W, int H) Rect(PictureImage i) => (i.X, i.Y, i.Width, i.Height);

    private static (int X, int Y, int W, int H) Rect(PgsSup.Picture p) => (p.X, p.Y, p.Width, p.Height);

    /// <summary>
    /// Takes every sample the pump queues for the played streams until each ends, with no player: the pump reads the whole
    /// file (every sink fed) at its own pace.
    /// </summary>
    private static async Task DrainAsync(MarqueeSource source)
    {
        async Task Drain(int stream)
        {
            while (await source.TakeQueuedAsync(stream).WaitAsync(Guard.HangGuard) is not null) { }
        }
        await Task.WhenAll(Drain(source.Video!.Index), Drain(source.Audio!.Index));
    }

    /// <summary>The size in bytes of a picture event of the file, decoded on its own (the palette's length is FFmpeg's).</summary>
    private static long PictureEventSize(string path, int stream, TimeSpan start)
    {
        using var file = new FileByteSource(path);
        using var demuxer = MediaDemuxer.Open(file);
        using var decoder = new PictureSubtitleDecoder(demuxer.Streams[stream], 0, 0);
        while (demuxer.TryReadPacket(out var packet))
        {
            if (packet.StreamIndex != stream) continue;
            foreach (var e in decoder.Decode(packet))
                if (e.Start == start) return e.SizeBytes;
        }
        throw new InvalidOperationException($"stream {stream} has no picture event at {start}");
    }

    /// <summary>
    /// A track's picture cues, in order: each a picture cue with no text, starting at its second (±1 ms), an event or a clear,
    /// open-ended (PGS gives no durations) and so lasting <see cref="SubtitleCue.MaxOpenPictureDuration"/>.
    /// </summary>
    private static void AssertOpenPictureCues((double Seconds, bool Clear)[] expected, SubtitleCue[] actual, string what)
    {
        Assert.True(expected.Length == actual.Length, $"{what}: {actual.Length} cues, expected {expected.Length}");
        for (int i = 0; i < expected.Length; i++)
        {
            var cue = actual[i];
            Assert.True(cue.IsPicture, $"{what} cue {i} is not a picture cue");
            Assert.Equal("", cue.Text);
            Assert.Equal(expected[i].Clear, cue.IsClear);
            Assert.True((cue.Start - TimeSpan.FromSeconds(expected[i].Seconds)).Duration() <= Tick,
                $"{what} cue {i} starts at {cue.Start}, expected {expected[i].Seconds} s");
            Assert.True(cue.OpenEnded, $"{what} cue {i} is not open-ended");
            Assert.Equal(SubtitleCue.MaxOpenPictureDuration, cue.Duration);
        }
    }

    /// <summary>The store has the cue's event under its id: same track and start (the cue timeline), the canvas and the images.</summary>
    private static PictureEvent AssertStored(MarqueeSource source, SubtitleCue cue, params PgsSup.Picture[] pictures)
    {
        Assert.True(source.Pictures.TryGet(cue.PictureId!.Value, out var stored), $"no event in the store for {cue}");
        Assert.Equal(cue.StreamIndex, stored.StreamIndex);
        Assert.Equal(cue.Start, stored.Start);
        Assert.Equal((PgsSup.CanvasWidth, PgsSup.CanvasHeight), (stored.CanvasWidth, stored.CanvasHeight));
        Assert.Equal(pictures.Select(Rect).ToHashSet(), stored.Images.Select(Rect).ToHashSet());
        Assert.All(stored.Images, i => Assert.Equal(i.Width * i.Height, i.Indices.Length));
        return stored;
    }

    /// <summary>
    /// <see cref="SyntheticClips.PicturePgsMkv"/>'s picture cues, all raised: track A shows <see cref="PgsSup.Bottom"/> at 1 s,
    /// <see cref="PgsSup.Bottom"/> and <see cref="PgsSup.Top"/> at 3 s and clears at 5 s; track B shows <see cref="PgsSup.Sdh"/>
    /// at 2 s and clears at 4 s. Each event's images are in the store under its cue's id (with the default cap every one
    /// fits); a clear has no store entry. Every cue has its own id.
    /// </summary>
    private static void AssertPgsPictures(MarqueeSource source, Cues cues)
    {
        Assert.Equal(TimeSpan.Zero, source.StartPosition); // so the cues sit where the .sup put them
        var a = cues.Of(PictureA);
        var b = cues.Of(PictureB);
        AssertOpenPictureCues([(1, false), (3, false), (5, true)], a, $"track A: {cues}");
        AssertOpenPictureCues([(2, false), (4, true)], b, $"track B: {cues}");
        Assert.Equal(5, cues.Raised.Length);
        Assert.Equal(5, cues.Raised.Select(c => c.PictureId).Distinct().Count());

        Assert.Null(AssertStored(source, a[0], PgsSup.Bottom).Duration);
        Assert.Null(AssertStored(source, a[1], PgsSup.Bottom, PgsSup.Top).Duration);
        Assert.Null(AssertStored(source, b[0], PgsSup.Sdh).Duration);
        foreach (var clear in new[] { a[2], b[1] })
            Assert.False(source.Pictures.TryGet(clear.PictureId!.Value, out _), $"the clear {clear} has a store entry");
    }

    [Trait("Category", "Playback")]
    [FfmpegFact]
    public async Task A_pgs_track_yields_picture_cues_whose_images_are_in_the_store()
    {
        using var source = Open(SyntheticClips.PicturePgsMkv());
        Assert.Equal([PictureA, PictureB], source.Tracks.Subtitles.Select(s => s.StreamIndex).ToArray());
        Assert.All(source.Tracks.Subtitles, s => Assert.True(s.IsPicture));
        Assert.Equal(0, source.Tracks.UnsupportedSubtitleCount);
        var cues = new Cues(source);

        var result = await MarqueeSourceTests.PlayAsync(source);

        MarqueeSourceTests.AssertPlayedToEnd(source, result);
        await Guard.WaitUntilAsync(() => cues.ReachedEnd, $"the pump reading to the end: {cues}");
        Assert.Equal(EndReason.EndOfMedia, source.EndedWith); // one end, recorded whichever way it was seen
        Assert.True(cues.PumpEnds <= 1, $"one run to the end raised Ended {cues.PumpEnds} times");
        AssertPgsPictures(source, cues);
    }

    [Trait("Category", "Playback")]
    [FfmpegFact]
    public async Task A_vobsub_track_yields_picture_cues_with_durations()
    {
        using var source = Open(SyntheticClips.PictureVobSubMkv());
        Assert.All(source.Tracks.Subtitles, s => Assert.True(s.IsPicture));
        var cues = new Cues(source);

        await DrainAsync(source);

        await Guard.WaitUntilAsync(() => cues.ReachedEnd, $"the pump reading to the end: {cues}");
        var a = cues.Of(PictureA);
        Assert.True(a.Length == 2, $"track A: {cues}");
        var near = TimeSpan.FromSeconds(0.1);
        for (int i = 0; i < 2; i++)
        {
            var cue = a[i];
            Assert.True(cue.IsPicture && !cue.IsClear && !cue.OpenEnded, $"track A cue {i}: {cues}");
            Assert.True((cue.Start - TimeSpan.FromSeconds(1 + 2 * i)).Duration() <= near, $"track A cue {i} starts at {cue.Start}");
            Assert.True((cue.Duration - TimeSpan.FromSeconds(2)).Duration() <= near, $"track A cue {i} lasts {cue.Duration}");
            Assert.True(source.Pictures.TryGet(cue.PictureId!.Value, out var stored), $"no event in the store for {cue}");
            Assert.Equal(cue.Start, stored.Start);
            Assert.Equal(cue.Duration, stored.Duration);
            Assert.Equal((PgsSup.CanvasWidth, PgsSup.CanvasHeight), (stored.CanvasWidth, stored.CanvasHeight));
            Assert.NotEmpty(stored.Images);
        }
    }

    [Trait("Category", "Playback")]
    [FfmpegFact]
    public async Task A_picture_cue_is_raised_once_and_a_reread_refills_the_store_under_its_id()
    {
        var path = SyntheticClips.PicturePgsMkv();
        // A cap that holds the 3 s event (both images) and nothing else: putting it drops the 1 s event, and refilling the
        // 1 s event after the seek back drops the 3 s one in turn (and the 3 s event's re-read drops the 1 s one again).
        long cap = PictureEventSize(path, PictureA, TimeSpan.FromSeconds(3));
        using var source = GuardedOpen.Open(new FileByteSource(path), NoDolby, s => new PcmDecoder(s), pictureStoreCapBytes: cap);
        Assert.Equal(cap, source.Pictures.CapBytes);
        var refills = new ConcurrentQueue<(MarqueeSource.DecodedCue Decoded, bool Stored)>();
        var cues = new Cues(source, d =>
        {
            // Looked up right here, on the pump thread, right after the refill's put: a later put under this cap drops it.
            if (d.Generation > 0 && d.Cue.StreamIndex == PictureA && !d.Cue.IsClear &&
                (d.Cue.Start - TimeSpan.FromSeconds(1)).Duration() <= Tick)
                refills.Enqueue((d, source.Pictures.TryGet(d.Cue.PictureId!.Value, out _)));
        });
        var landed = new TaskCompletionSource<(TimeSpan Actual, TimeSpan? ReadTo)>(TaskCreationOptions.RunContinuationsAsynchronously);
        source.SeekLanded += (_, actual, readTo) => landed.TrySetResult((actual, readTo));
        long firstId = 0;

        var result = await MarqueeSourceTests.PlayAsync(source, whilePlaying: async session =>
        {
            await Guard.WaitUntilAsync(() => cues.ReachedEnd, $"the pump reading to the end: {cues}");
            Assert.Equal(5, cues.Raised.Length); // all of them, before the seek
            firstId = cues.Of(PictureA)[0].PictureId!.Value;
            // Not vacuous: the 1 s event is gone from the store before the seek, so only a refill can bring it back.
            Assert.False(source.Pictures.TryGet(firstId, out _), $"the 1 s event is still stored under the cap: {cues}");
            session.Position = TimeSpan.Zero;
            session.MediaPlayer.Play(); // as in Seeking_back_to_the_start_after_the_end_raises_no_cue_twice
            var (actual, readTo) = await Guard.ResultAsync(landed.Task, "the seek back to 0 landing");
            Assert.Equal(TimeSpan.Zero, actual);
            // The read position: the whole file was read before the seek, so it is the last subtitle packet's time. A PGS cue
            // starts at its packet's time (start_display_time is 0), so that is the latest cue start.
            Assert.Equal(cues.Raised.Max(c => c.Start), readTo);
            await Guard.WaitUntilAsync(() => !refills.IsEmpty, $"the 1 s event read again after the seek: {cues}");
        });

        Assert.True(result.Failure is null, result.ToString());
        Assert.NotEmpty(refills);
        Assert.All(refills, r =>
        {
            Assert.True(r.Decoded.Duplicate, $"the re-read {r.Decoded.Cue} was raised again");
            Assert.Equal(firstId, r.Decoded.Cue.PictureId);
            Assert.True(r.Stored, $"the re-read put no images back under id {firstId}");
        });
        Assert.Equal(5, cues.Raised.Length);
        Assert.Equal(5, cues.Raised.Select(c => c.PictureId).Distinct().Count());
    }

    [Trait("Category", "Playback")]
    [FfmpegFact]
    public async Task Picture_cues_flow_from_a_non_seekable_source()
    {
        using var source = GuardedOpen.Open(
            new NonSeekableSource(new FileByteSource(SyntheticClips.PicturePgsMkv())), NoDolby, s => new PcmDecoder(s));
        Assert.False(source.Mss.CanSeek);
        var cues = new Cues(source);

        await DrainAsync(source);

        await Guard.WaitUntilAsync(() => cues.ReachedEnd, $"the pump reading to the end: {cues}");
        AssertPgsPictures(source, cues);
    }

    [FfmpegFact]
    public void A_handler_that_throws_does_not_stop_the_others_or_the_pump()
    {
        using var source = Open(SyntheticClips.MultiLanguageMkv());
        var logs = new ConcurrentQueue<string>();
        source.Log += logs.Enqueue;
        source.SubtitleCueReady += _ => throw new InvalidOperationException("a broken subscriber");
        var cues = new Cues(source);

        // Not played: the pump reads ahead on its own as far as its queues allow, past the first cue (1 s) of each track.
        Guard.WaitUntil(() => source.IsPumpIdle, "the pump filling its queues");
        Assert.Equal([5, 6, 7, 8], cues.Raised.Where(c => (c.Start - TimeSpan.FromSeconds(1)).Duration() <= Tick)
            .Select(c => c.StreamIndex).Order().ToArray());
        Assert.Contains(logs, l => l.Contains("a broken subscriber", StringComparison.Ordinal));
    }

    [FfmpegFact]
    public void SinkReadPosition_follows_the_latest_subtitle_packet()
    {
        // The cue lead's read side (M9). Not played: the pump reads ahead until its queues are full, then idles. Whether that
        // read reaches the 5 s "Line two" packet depends on the muxer's interleaving at the queue cap (pre-flight F9), so the
        // check is against the seam, not a fixed time: the read position is the latest subtitle packet handed on, and an SRT
        // cue starts at its packet's time, on the same 0-based timeline. The raised cues are replayed to a late subscriber,
        // so none read before this subscription is missed.
        using var source = Open(SyntheticClips.ChaptersMkv());
        var cues = new Cues(source);

        Guard.WaitUntil(() => source.IsPumpIdle, "the pump filling its queues");
        var raised = cues.Raised;
        Assert.True(raised.Length > 0, $"no cue read before the pump idled: {cues}");
        var latest = raised.Max(c => c.Start);
        Assert.True(latest >= TimeSpan.FromSeconds(1) - Tick, $"the 1 s \"Line one\" packet was not read: {cues}");
        Assert.Equal(latest, source.SinkReadPosition);
    }
}
