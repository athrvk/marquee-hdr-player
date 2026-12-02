using System.Collections.Concurrent;
using System.Security.Cryptography;
using Marquee.Core.Demux;
using Marquee.Core.IO;
using Marquee.Core.Tests.Fixtures;
using Marquee.Core.Tests.IO;
using Step = Marquee.Core.Demux.MediaDemuxer.SeekProbeStep;

namespace Marquee.Core.Tests.Demux;

/// <summary>
/// MPEG-TS has no keyframe index, so FFmpeg's seek lands on whatever packet is at the byte position it finds; the demuxer
/// probes forward to the first video keyframe and steps back until that keyframe is at or before the target (fix 0.8.1,
/// F1). The long-GOP clips have a keyframe every 10 s, starting at about 1.42 s (one without B-frames, one with 3);
/// expected keyframes always come from a straight read of the same clip.
/// </summary>
public class MpegTsSeekTests
{
    /// <summary>Both long-GOP clips: packets in presentation order, and in decode order with B-frames.</summary>
    public static IEnumerable<string> LongGopClips() => [SyntheticClips.H264LongGopTs(), SyntheticClips.H264LongGopBframesTs()];

    private static List<DemuxPacket> ReadAll(MediaDemuxer demuxer)
    {
        var packets = new List<DemuxPacket>();
        while (demuxer.TryReadPacket(out var packet)) packets.Add(packet);
        return packets;
    }

    private static readonly ConcurrentDictionary<string, List<DemuxPacket>> Baselines = new();

    /// <summary>Every packet of a clip, read straight through by a fresh demuxer (no seek).</summary>
    private static List<DemuxPacket> Baseline(string path) => Baselines.GetOrAdd(path, p =>
    {
        using var source = new FileByteSource(p);
        using var demuxer = MediaDemuxer.Open(source);
        return ReadAll(demuxer);
    });

    private static int VideoIndex(MediaDemuxer demuxer) => Assert.Single(demuxer.Streams, s => s.Kind == StreamKind.Video).Index;

    /// <summary>A clip's video keyframes (presentation times), in order, from a straight read.</summary>
    private static List<TimeSpan> Keyframes(string path, int video) =>
        Baseline(path).Where(p => p.StreamIndex == video && p.IsKeyframe).Select(p => p.Timestamp).ToList();

    /// <summary>
    /// The first video keyframe read after a seek: where playback starts (the pump drops the video packets before it, and
    /// the probe's replay can begin with some, read on the way to it).
    /// </summary>
    private static DemuxPacket FirstKeyframe(MediaDemuxer demuxer, int video)
    {
        while (demuxer.TryReadPacket(out var packet))
            if (packet.StreamIndex == video && packet.IsKeyframe) return packet;
        throw new Xunit.Sdk.XunitException("no video keyframe after the seek");
    }

    /// <summary>A packet's identity, bytes included.</summary>
    private static (int Stream, TimeSpan Timestamp, int Length, string Hash) Key(DemuxPacket p) =>
        (p.StreamIndex, p.Timestamp, p.Data.Length, Convert.ToHexString(SHA256.HashData(p.Data)));

    /// <summary>Runs a seek on another thread under the hang guard (a probe that loops would hang the test, not pass it).</summary>
    private static void GuardedSeek(MediaDemuxer demuxer, TimeSpan target)
    {
        var seek = Task.Run(() => demuxer.Seek(target));
        Guard.Completed(seek, $"seeking to {target}");
        seek.GetAwaiter().GetResult();
    }

    [FfmpegFact]
    public void The_long_gop_clips_have_their_keyframes_10_s_apart_and_subtitles()
    {
        foreach (var path in LongGopClips())
        {
            using var source = new FileByteSource(path);
            using var demuxer = MediaDemuxer.Open(source);
            Assert.Equal("mpegts", demuxer.FormatName);
            Assert.Single(demuxer.Streams, s => s.CodecName == "aac");
            var subtitle = Assert.Single(demuxer.Streams, s => s.Kind == StreamKind.Subtitle);
            int video = VideoIndex(demuxer);

            var keys = Keyframes(path, video);
            Assert.Equal(6, keys.Count);
            for (int i = 1; i < keys.Count; i++) Assert.Equal(TimeSpan.FromSeconds(10), keys[i] - keys[i - 1]);
            Assert.True(Baseline(path).Count(p => p.StreamIndex == subtitle.Index) >= 20, "too few subtitle packets");
        }

        // The B-frame clip really reorders: some video packet decodes before it is shown.
        var bframes = SyntheticClips.H264LongGopBframesTs();
        Assert.Contains(Baseline(bframes), p => p.DecodeTimestamp is { } dts && dts < p.Timestamp && !p.IsKeyframe);
    }

    [FfmpegFact]
    public void A_seek_between_keyframes_lands_on_the_keyframe_at_or_before_the_target()
    {
        foreach (var path in LongGopClips())
        {
            using var source = new FileByteSource(path);
            using var demuxer = MediaDemuxer.Open(source);
            int video = VideoIndex(demuxer);
            var keys = Keyframes(path, video);

            // Midway, just after a keyframe, just before the next one; and exactly on one. In shuffled order, so each seek
            // starts from somewhere else.
            var cases = new List<(TimeSpan Target, TimeSpan Expected)>();
            for (int i = 0; i + 1 < keys.Count; i++)
            {
                cases.Add((keys[i] + (keys[i + 1] - keys[i]) / 2, keys[i]));
                cases.Add((keys[i] + TimeSpan.FromSeconds(0.5), keys[i]));
                cases.Add((keys[i + 1] - TimeSpan.FromSeconds(0.2), keys[i]));
                cases.Add((keys[i + 1], keys[i + 1]));
            }
            foreach (var (target, expected) in cases.OrderBy(c => (c.Target.Ticks * 7919) % 1000003))
            {
                GuardedSeek(demuxer, target);
                Assert.InRange(demuxer.LastSeekProbePasses, 1, 6);
                var landed = FirstKeyframe(demuxer, video).Timestamp;
                Assert.True(expected == landed, $"{Path.GetFileName(path)}: seek to {target} landed at {landed}, expected {expected}");
            }
        }
    }

    [FfmpegFact]
    public void A_seek_past_the_last_keyframe_lands_on_it()
    {
        // The first pass reads to the end of the file without meeting a keyframe: that counts as one after the target.
        foreach (var path in LongGopClips())
        {
            using var source = new FileByteSource(path);
            using var demuxer = MediaDemuxer.Open(source);
            int video = VideoIndex(demuxer);
            var last = Keyframes(path, video)[^1];
            var end = Baseline(path).Where(p => p.StreamIndex == video).Max(p => p.Timestamp);

            GuardedSeek(demuxer, end);

            Assert.Equal(last, FirstKeyframe(demuxer, video).Timestamp);
        }
    }

    [FfmpegFact]
    public void A_target_before_the_first_keyframe_lands_at_the_start()
    {
        var path = SyntheticClips.H264LongGopTs();
        using var source = new FileByteSource(path);
        using var demuxer = MediaDemuxer.Open(source);
        int video = VideoIndex(demuxer);
        var keys = Keyframes(path, video);
        Assert.True(keys[0] > TimeSpan.FromSeconds(1), "the clip should start after 1 s (MPEG-TS's usual offset)");

        foreach (var target in new[] { TimeSpan.FromSeconds(0.5), TimeSpan.Zero, keys[0] - TimeSpan.FromTicks(1), TimeSpan.FromSeconds(-3) })
        {
            // Start each from far away, so the seek has to move.
            GuardedSeek(demuxer, TimeSpan.FromSeconds(45));
            GuardedSeek(demuxer, target);

            Assert.InRange(demuxer.LastSeekProbePasses, 1, 2);
            Assert.Equal(keys[0], FirstKeyframe(demuxer, video).Timestamp);
        }
    }

    [FfmpegFact]
    public void A_ts_that_starts_late_stops_stepping_at_its_start()
    {
        // The media starts at about 601.4 s. Stepping back 2, 4, 8 ... s toward raw 0 would take every pass; a step that
        // reaches the media's start goes to the data start, so a target before the first keyframe takes at most two passes.
        foreach (var path in new[] { SyntheticClips.LateStartTs(), SyntheticClips.LateStartBframesTs() })
        {
            using var source = new FileByteSource(path);
            using var demuxer = MediaDemuxer.Open(source);
            int video = VideoIndex(demuxer);
            var keys = Keyframes(path, video);
            var start = Assert.NotNull(demuxer.StartTime);
            Assert.True(start > TimeSpan.FromSeconds(600), $"the clip starts at {start}");
            Assert.True(keys[0] >= start);

            var targets = new[]
            {
                keys[0] - TimeSpan.FromMilliseconds(1), // just before the first keyframe
                start,
                start - TimeSpan.FromSeconds(0.5),
                TimeSpan.Zero, // the timeline's 0 in a player that forgot the start offset
            };
            foreach (var target in targets)
            {
                GuardedSeek(demuxer, keys[1] + TimeSpan.FromSeconds(3));
                GuardedSeek(demuxer, target);

                Assert.InRange(demuxer.LastSeekProbePasses, 1, 2);
                Assert.Equal(keys[0], FirstKeyframe(demuxer, video).Timestamp);
            }
        }
    }

    [FfmpegFact]
    public void With_uneven_gops_a_seek_lands_on_the_last_keyframe_at_or_before_the_target()
    {
        // Keyframes at about 1.4, 19.4, 23.4 and 33.8 s. A pass from 17.4 s meets 19.4 first; the landing must still be the
        // last keyframe at or before the target (23.4 for a target between 23.4 and 33.8), never the first one a pass meets.
        foreach (var path in new[] { SyntheticClips.UnevenGopTs(), SyntheticClips.UnevenGopBframesTs() })
        {
            using var source = new FileByteSource(path);
            using var demuxer = MediaDemuxer.Open(source);
            int video = VideoIndex(demuxer);
            var keys = Keyframes(path, video);
            string name = Path.GetFileName(path);
            Assert.Equal(4, keys.Count);
            Assert.InRange(keys[2] - keys[1], TimeSpan.FromSeconds(3.9), TimeSpan.FromSeconds(4.1));

            TimeSpan Expected(TimeSpan target) => keys.Last(k => k <= target);

            var targets = new List<TimeSpan>();
            foreach (var k in keys.Skip(1))
                targets.AddRange([k - TimeSpan.FromSeconds(0.3), k, k + TimeSpan.FromSeconds(0.3), k + TimeSpan.FromSeconds(1.7), k + TimeSpan.FromSeconds(3.5)]);
            targets.AddRange([keys[2] + TimeSpan.FromSeconds(8), keys[2] + TimeSpan.FromSeconds(9.6), keys[3] + TimeSpan.FromSeconds(9)]);
            foreach (var target in targets.OrderBy(t => (t.Ticks * 7919) % 1000003))
            {
                GuardedSeek(demuxer, target);
                var landed = FirstKeyframe(demuxer, video).Timestamp;
                Assert.True(Expected(target) == landed, $"{name}: seek to {target} landed at {landed}, expected {Expected(target)}");
            }

            // A forward skip from between the two close keyframes (as the skip key does from the position the bar shows):
            // it must not land behind where playback was.
            var position = keys[1] + TimeSpan.FromSeconds(2);
            GuardedSeek(demuxer, position);
            Assert.Equal(keys[1], FirstKeyframe(demuxer, video).Timestamp);
            var forward = position + TimeSpan.FromSeconds(10);
            GuardedSeek(demuxer, forward);
            var after = FirstKeyframe(demuxer, video).Timestamp;
            Assert.Equal(keys[2], after);
            Assert.True(after >= position, $"{name}: a forward skip from {position} landed behind it, at {after}");
        }
    }

    [FfmpegFact]
    public void Packets_after_the_landing_are_complete_across_the_replay()
    {
        foreach (var path in LongGopClips())
        {
            var baseline = Baseline(path);
            using var source = new FileByteSource(path);
            using var demuxer = MediaDemuxer.Open(source);
            int video = VideoIndex(demuxer);
            int audio = Assert.Single(demuxer.Streams, s => s.Kind == StreamKind.Audio).Index;
            int subtitle = Assert.Single(demuxer.Streams, s => s.Kind == StreamKind.Subtitle).Index;
            var keys = Keyframes(path, video);
            string name = Path.GetFileName(path);

            // Between the 3rd and 4th keyframes, nearer the 4th: the first passes are too late, so a later pass is accepted
            // and its packets are replayed (the dropped passes' packets must not show up).
            var target = keys[3] - TimeSpan.FromSeconds(1.4);
            GuardedSeek(demuxer, target);
            Assert.True(demuxer.LastSeekProbePasses >= 2, $"{name}: only {demuxer.LastSeekProbePasses} pass(es): no pass was dropped");
            int replayed = demuxer.KeptCount;

            var read = ReadAll(demuxer);
            Assert.True(replayed > 0 && replayed <= read.Count);

            // The replayed packets hold every stream; their video starts at the landing keyframe and runs on to about the target.
            var replay = read.Take(replayed).ToList();
            var replayVideo = replay.Where(p => p.StreamIndex == video).ToList();
            Assert.Equal((keys[2], true), (replayVideo[0].Timestamp, replayVideo[0].IsKeyframe));
            Assert.True(replayVideo.Count > 24 * 5, $"{name}: the replay's video stops at {replayVideo[^1].Timestamp}, before the target");
            Assert.Contains(replay, p => p.StreamIndex == audio);
            Assert.Contains(replay, p => p.StreamIndex == subtitle);
            Assert.Contains(read.Skip(replayed), p => p.StreamIndex == subtitle);

            // Per stream, what is read after the seek is one unbroken run of the straight read, to its end: nothing lost or
            // repeated across the replay, bytes included.
            foreach (int stream in new[] { video, audio, subtitle })
            {
                var expected = baseline.Where(p => p.StreamIndex == stream).Select(Key).ToList();
                var actual = read.Where(p => p.StreamIndex == stream).Select(Key).ToList();
                Assert.NotEmpty(actual);
                int start = expected.IndexOf(actual[0]);
                Assert.True(start >= 0, $"{name} stream {stream}: the first packet after the seek ({actual[0].Timestamp}) is not in the straight read");
                Assert.Equal(expected.Skip(start), actual);
            }
        }
    }

    [FfmpegFact]
    public void A_pass_stops_once_the_video_decodes_past_the_target()
    {
        // A target 0.5 s after a keyframe: the first pass lands past that keyframe, and the next one is 9.5 s on. The pass
        // stops at the first video packet that decodes after the target instead of reading that whole GOP.
        foreach (var path in LongGopClips())
        {
            var baseline = Baseline(path);
            using var source = new CountingSource(new FileByteSource(path));
            using var demuxer = MediaDemuxer.Open(source);
            int video = VideoIndex(demuxer);
            var keys = Keyframes(path, video);
            var target = keys[1] + TimeSpan.FromSeconds(0.5);
            string name = Path.GetFileName(path);

            var reads = new Dictionary<int, (int Packets, long Bytes)>();
            long passStart = 0;
            demuxer.SeekProbeHook = (step, pass) =>
            {
                if (step == Step.AfterSeek) passStart = source.BytesRead;
                if (step == Step.AfterRead) reads[pass] = (demuxer.KeptCount, source.BytesRead - passStart);
            };
            GuardedSeek(demuxer, target);
            demuxer.SeekProbeHook = null;

            Assert.Equal(2, demuxer.LastSeekProbePasses);
            Assert.Equal(keys[1], FirstKeyframe(demuxer, video).Timestamp);

            // What reading on to the next keyframe would have meant: every packet from the target to it, and its bytes.
            int gopIndex = baseline.FindIndex(p => p.StreamIndex == video && p.Timestamp > target);
            int nextKey = baseline.FindIndex(p => p.StreamIndex == video && p.IsKeyframe && p.Timestamp == keys[2]);
            var gop = baseline.Skip(gopIndex).Take(nextKey - gopIndex + 1).ToList();
            long gopBytes = gop.Sum(p => (long)p.Data.Length);
            Assert.True(gop.Count > 500, $"{name}: the GOP should hold hundreds of packets, has {gop.Count}");

            var dropped = reads[1];
            Assert.True(dropped.Packets * 20 < gop.Count, $"{name}: the dropped pass kept {dropped.Packets} packets; the GOP has {gop.Count}");
            Assert.True(dropped.Bytes * 4 < gopBytes, $"{name}: the dropped pass read {dropped.Bytes} bytes; the GOP has {gopBytes}");
        }
    }

    [FfmpegFact]
    public void An_interrupt_during_the_probe_read_throws_and_needs_a_seek()
    {
        foreach (var path in LongGopClips())
        {
            List<DemuxPacket> clean;
            TimeSpan target;
            using (var plain = new FileByteSource(path))
            using (var reference = MediaDemuxer.Open(plain))
            {
                target = Keyframes(path, VideoIndex(reference))[3] - TimeSpan.FromSeconds(1.4);
                reference.Seek(target);
                clean = ReadAll(reference);
            }

            // After the pass's FFmpeg seek (its timestamp search done), so the sticky interrupt ends the probe's own read; and
            // before a retried pass's FFmpeg seek, so it ends that search.
            foreach (var (when, interruptedPass) in new[] { (Step.AfterSeek, 2), (Step.AfterSeek, 3), (Step.BeforeSeek, 2), (Step.BeforeSeek, 3) })
            {
                using var readAhead = new ReadAheadSource(new FileByteSource(path), 64 * 1024);
                using var demuxer = MediaDemuxer.Open(readAhead);
                Assert.True(demuxer.TryReadPacket(out _));

                var seen = new List<(Step, int)>();
                demuxer.SeekProbeHook = (step, pass) =>
                {
                    seen.Add((step, pass));
                    if (step == when && pass == interruptedPass) readAhead.InterruptRead();
                };
                Assert.Throws<ReadInterruptedException>(() => demuxer.Seek(target));
                Assert.Equal((when, interruptedPass), seen[^1]);
                Assert.DoesNotContain(seen, s => s.Item1 == Step.Fallback);
                Assert.Equal(0, demuxer.KeptCount);

                // Nothing is served until a seek succeeds: no kept packet, no false end of stream.
                Assert.Throws<ReadInterruptedException>(() => demuxer.TryReadPacket(out _));
                Assert.Throws<ReadInterruptedException>(() => demuxer.TryReadPacket(out _));

                demuxer.SeekProbeHook = null;
                readAhead.ClearInterrupt();
                demuxer.Seek(target);
                Assert.Equal(clean.Select(Key), ReadAll(demuxer).Select(Key));
            }
        }
    }

    [FfmpegFact]
    public void A_retried_pass_whose_seek_fails_falls_back_to_the_previous_pass()
    {
        var path = SyntheticClips.H264LongGopTs();
        using var source = new SeekFailingSource(new FileByteSource(path));
        using var demuxer = MediaDemuxer.Open(source);
        int video = VideoIndex(demuxer);
        var keys = Keyframes(path, video);
        var target = keys[3] - TimeSpan.FromSeconds(1.4);

        // The second pass's FFmpeg seek fails at the source; the seek back to the first pass's point works again.
        var seen = new List<(Step, int)>();
        demuxer.SeekProbeHook = (step, pass) =>
        {
            seen.Add((step, pass));
            if (step == Step.BeforeSeek && pass == 2) source.FailSeek = true;
            if (step == Step.Fallback) source.FailSeek = false;
        };
        GuardedSeek(demuxer, target);

        Assert.Contains((Step.Fallback, 2), seen);
        Assert.True(source.FailedSeeks > 0, "the second pass's seek never reached the source");
        Assert.Equal(2, demuxer.LastSeekProbePasses);
        Assert.Equal(0, demuxer.KeptCount);

        // Reading on from the first pass's landing, as a seek without the probe would: its next keyframe, then to the end.
        Assert.Equal(keys[3], FirstKeyframe(demuxer, video).Timestamp);
        ReadAll(demuxer);
    }

    [FfmpegFact]
    public void Data_ffmpeg_cannot_parse_ends_the_probe_with_that_pass()
    {
        var path = SyntheticClips.H264LongGopTs();
        using var source = new FileByteSource(path);
        using var demuxer = MediaDemuxer.Open(source);
        int video = VideoIndex(demuxer);
        var keys = Keyframes(path, video);

        // The second pass's first packet read fails as unparseable data: that pass is taken as it is (nothing kept), and
        // reading goes on from where it stopped.
        bool armed = false;
        demuxer.ReadFaultForTests = () =>
        {
            if (!armed) return false;
            armed = false;
            return true;
        };
        demuxer.SeekProbeHook = (step, pass) => armed |= step == Step.AfterSeek && pass == 2;
        GuardedSeek(demuxer, keys[3] - TimeSpan.FromSeconds(1.4));
        demuxer.SeekProbeHook = null;

        Assert.Equal(2, demuxer.LastSeekProbePasses);
        Assert.Equal(0, demuxer.KeptCount);
        Assert.Equal(keys[3], FirstKeyframe(demuxer, video).Timestamp); // the pass from 2 s earlier still lands after it
        ReadAll(demuxer);
    }

    [FfmpegFact]
    public void Other_containers_audio_only_ts_and_ts_with_video_off_take_the_plain_seek()
    {
        var cases = new (string Path, Func<MediaDemuxer, IReadOnlySet<int>?> Active)[]
        {
            (SyntheticClips.HevcEac3LongMkv(), _ => null),
            (SyntheticClips.H264AacLongMp4(), _ => null),
            (SyntheticClips.AacOnlyTs(), _ => null),
            (SyntheticClips.H264LongGopTs(), d => d.Streams.Where(s => s.Kind != StreamKind.Video).Select(s => s.Index).ToHashSet()),
        };
        foreach (var (path, active) in cases)
        {
            using var source = new CountingSource(new FileByteSource(path));
            using var demuxer = MediaDemuxer.Open(source);
            if (active(demuxer) is { } streams) demuxer.SetActiveStreams(streams);
            demuxer.Seek(TimeSpan.FromSeconds(3)); // Matroska reads its cues on the first seek

            foreach (var target in new[] { 7.3, 13.1, 4.9 })
            {
                long before = source.BytesRead;
                GuardedSeek(demuxer, TimeSpan.FromSeconds(target));
                Assert.Equal(0, demuxer.LastSeekProbePasses);
                Assert.Equal(0, demuxer.KeptCount);
                if (!path.EndsWith(".ts", StringComparison.Ordinal))
                    Assert.True(source.BytesRead == before, $"{Path.GetFileName(path)}: the seek to {target} read {source.BytesRead - before} bytes");
                Assert.True(demuxer.TryReadPacket(out _), Path.GetFileName(path));
            }
        }
    }

    [FfmpegFact]
    public void The_probe_accepts_a_pass_at_its_byte_limit()
    {
        var path = SyntheticClips.H264LongGopTs();
        using var source = new FileByteSource(path);
        using var demuxer = MediaDemuxer.Open(source);
        int video = VideoIndex(demuxer);
        var keys = Keyframes(path, video);
        demuxer.SeekProbeLimitBytes = 1;

        GuardedSeek(demuxer, keys[3] - TimeSpan.FromSeconds(1.4));

        // The first pass that reads a byte from the source is taken as it is (a pass can be served from FFmpeg's buffer):
        // fewer passes than the 4 the full probe takes, and a landing after the target, as without the probe.
        Assert.InRange(demuxer.LastSeekProbePasses, 1, 3);
        Assert.Equal(keys[3], FirstKeyframe(demuxer, video).Timestamp);
    }

    [FfmpegFact]
    public void The_probe_stops_after_six_passes()
    {
        // One keyframe, at the start: every pass from the end steps back without meeting one, and p stays above the start.
        using var source = new FileByteSource(SyntheticClips.SingleKeyframeTs());
        using var demuxer = MediaDemuxer.Open(source);

        GuardedSeek(demuxer, TimeSpan.FromSeconds(71));

        Assert.Equal(6, demuxer.LastSeekProbePasses);
        ReadAll(demuxer); // the accepted pass reads on to the end
    }

    [FfmpegFact]
    public void A_corrupt_range_during_the_probe_still_completes_the_seek()
    {
        var bytes = File.ReadAllBytes(SyntheticClips.H264LongGopTs());
        int video;
        List<TimeSpan> keys;
        using (var plain = new MemoryByteSource(bytes))
        using (var reference = MediaDemuxer.Open(plain))
        {
            video = VideoIndex(reference);
            keys = Keyframes(SyntheticClips.H264LongGopTs(), video);
        }

        // Garbage over roughly 18-33 s of the file (it is close to constant bit rate): the probe for a target at 30 s
        // reads into it on every pass, and the keyframe at about 21.4 s is likely destroyed.
        var garbage = new Random(1);
        int from = (int)(bytes.Length * 18L / 62), to = (int)(bytes.Length * 33L / 62);
        garbage.NextBytes(bytes.AsSpan(from, to - from));

        using var source = new MemoryByteSource(bytes);
        using var demuxer = MediaDemuxer.Open(source);
        GuardedSeek(demuxer, keys[2] + TimeSpan.FromSeconds(8.6));
        Assert.InRange(demuxer.LastSeekProbePasses, 1, 6);

        var reading = Task.Run(() => ReadAll(demuxer));
        Guard.Completed(reading, "reading on after the seek");
        Assert.NotEmpty(reading.Result);
    }

    /// <summary>Counts the bytes read through it.</summary>
    private sealed class CountingSource(IByteSource inner) : IByteSource
    {
        public long BytesRead { get; private set; }
        public long Length => inner.Length;
        public bool CanSeek => inner.CanSeek;
        public long Position => inner.Position;

        public int Read(Span<byte> buffer)
        {
            int n = inner.Read(buffer);
            BytesRead += n;
            return n;
        }

        public long Seek(long offset) => inner.Seek(offset);
        public void InterruptRead() => inner.InterruptRead();
        public void ClearInterrupt() => inner.ClearInterrupt();
        public void Dispose() => inner.Dispose();
    }

    /// <summary>Fails every Seek with <see cref="SourceFailedException"/> while <see cref="FailSeek"/> is set.</summary>
    private sealed class SeekFailingSource(IByteSource inner) : IByteSource
    {
        public bool FailSeek { get; set; }
        public int FailedSeeks { get; private set; }
        public long Length => inner.Length;
        public bool CanSeek => inner.CanSeek;
        public long Position => inner.Position;
        public int Read(Span<byte> buffer) => inner.Read(buffer);

        public long Seek(long offset)
        {
            if (!FailSeek) return inner.Seek(offset);
            FailedSeeks++;
            throw new SourceFailedException("simulated seek failure");
        }

        public void InterruptRead() => inner.InterruptRead();
        public void ClearInterrupt() => inner.ClearInterrupt();
        public void Dispose() => inner.Dispose();
    }
}
