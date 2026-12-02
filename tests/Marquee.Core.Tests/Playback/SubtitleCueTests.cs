using System.Collections.Concurrent;
using Marquee.Core.Audio;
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

        public Cues(MarqueeSource source)
        {
            _source = source;
            source.SubtitleCueDecoded = _decoded.Enqueue;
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
            $"pump ends={PumpEnds} endedWith={_source.EndedWith?.ToString() ?? "none"} raised=[{string.Join(" | ", Raised.Select(c => $"{c.StreamIndex}@{c.Start}+{c.Duration} '{c.Text}'"))}] " +
            $"decoded={Decoded.Length} duplicates={Decoded.Count(d => d.Duplicate)}";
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
        source.SeekLanded += (_, actual) => landed.TrySetResult(actual);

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

    [Trait("Category", "Playback")]
    [FfmpegFact]
    public async Task An_image_subtitle_track_yields_no_cues_and_playback_ends_normally()
    {
        using var source = Open(SyntheticClips.PgsOnlyMkv());
        Assert.True(Assert.Single(source.Tracks.Subtitles).IsPicture);
        Assert.Equal(0, source.Tracks.UnsupportedSubtitleCount);
        var cues = new Cues(source);
        var length = TimeSpan.FromSeconds(4);

        var result = await MarqueeSourceTests.PlayAsync(source, length);

        MarqueeSourceTests.AssertPlayedToEnd(source, result, length);
        await Guard.WaitUntilAsync(() => cues.ReachedEnd, $"the pump reading to the end: {cues}");
        Assert.Equal(EndReason.EndOfMedia, source.EndedWith); // one end, recorded whichever way it was seen
        Assert.True(cues.PumpEnds <= 1, $"one run to the end raised Ended {cues.PumpEnds} times");
        Assert.Empty(cues.Raised);
        Assert.Empty(cues.Decoded);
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
}
