using System.Security.Cryptography;
using Marquee.Core.Demux;
using Marquee.Core.IO;
using Marquee.Core.Tests.Fixtures;
using Marquee.Core.Tests.IO;

namespace Marquee.Core.Tests.Demux;

/// <summary>
/// MPEG-TS has no keyframe index, so FFmpeg's seek lands on whatever packet is at the byte position it finds; the demuxer
/// probes forward to the first video keyframe and steps back until that keyframe is at or before the target (fix 0.8.1,
/// F1). The clip has a keyframe every 10 s, starting at about 1.42 s; expected keyframes come from a straight read.
/// </summary>
public class MpegTsSeekTests
{
    private static List<DemuxPacket> ReadAll(MediaDemuxer demuxer)
    {
        var packets = new List<DemuxPacket>();
        while (demuxer.TryReadPacket(out var packet)) packets.Add(packet);
        return packets;
    }

    private static readonly Lazy<List<DemuxPacket>> LongGopBaseline = new(() =>
    {
        using var source = new FileByteSource(SyntheticClips.H264LongGopTs());
        using var demuxer = MediaDemuxer.Open(source);
        return ReadAll(demuxer);
    });

    private static int VideoIndex(MediaDemuxer demuxer) => Assert.Single(demuxer.Streams, s => s.Kind == StreamKind.Video).Index;

    /// <summary>The video keyframes of the long-GOP clip, in order, from a straight read.</summary>
    private static List<TimeSpan> Keyframes(int video) =>
        LongGopBaseline.Value.Where(p => p.StreamIndex == video && p.IsKeyframe).Select(p => p.Timestamp).ToList();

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
    public void The_long_gop_clip_has_its_keyframes_10_s_apart_and_subtitles()
    {
        using var source = new FileByteSource(SyntheticClips.H264LongGopTs());
        using var demuxer = MediaDemuxer.Open(source);
        Assert.Equal("mpegts", demuxer.FormatName);
        Assert.Single(demuxer.Streams, s => s.CodecName == "aac");
        var subtitle = Assert.Single(demuxer.Streams, s => s.Kind == StreamKind.Subtitle);

        var keys = Keyframes(VideoIndex(demuxer));
        Assert.Equal(6, keys.Count);
        for (int i = 1; i < keys.Count; i++) Assert.Equal(TimeSpan.FromSeconds(10), keys[i] - keys[i - 1]);
        Assert.True(LongGopBaseline.Value.Count(p => p.StreamIndex == subtitle.Index) >= 20, "too few subtitle packets");
    }

    [FfmpegFact]
    public void A_seek_between_keyframes_lands_on_the_keyframe_at_or_before_the_target()
    {
        using var source = new FileByteSource(SyntheticClips.H264LongGopTs());
        using var demuxer = MediaDemuxer.Open(source);
        int video = VideoIndex(demuxer);
        var keys = Keyframes(video);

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
            Assert.True(expected == FirstKeyframe(demuxer, video).Timestamp, $"seek to {target}: expected the keyframe at {expected}");
        }
    }

    [FfmpegFact]
    public void A_seek_past_the_last_keyframe_lands_on_it()
    {
        // The first pass reads to the end of the file without meeting a keyframe: that counts as one after the target.
        using var source = new FileByteSource(SyntheticClips.H264LongGopTs());
        using var demuxer = MediaDemuxer.Open(source);
        int video = VideoIndex(demuxer);
        var last = Keyframes(video)[^1];
        var end = LongGopBaseline.Value.Where(p => p.StreamIndex == video).Max(p => p.Timestamp);

        GuardedSeek(demuxer, end);

        Assert.Equal(last, FirstKeyframe(demuxer, video).Timestamp);
    }

    [FfmpegFact]
    public void A_target_before_the_first_keyframe_lands_at_the_start()
    {
        using var source = new FileByteSource(SyntheticClips.H264LongGopTs());
        using var demuxer = MediaDemuxer.Open(source);
        int video = VideoIndex(demuxer);
        var keys = Keyframes(video);
        Assert.True(keys[0] > TimeSpan.FromSeconds(1), "the clip should start after 1 s (MPEG-TS's usual offset)");

        foreach (var target in new[] { TimeSpan.FromSeconds(0.5), TimeSpan.Zero, keys[0] - TimeSpan.FromTicks(1), TimeSpan.FromSeconds(-3) })
        {
            // Start each from far away, so the seek has to move.
            GuardedSeek(demuxer, TimeSpan.FromSeconds(45));
            GuardedSeek(demuxer, target);

            // p reaches 0 within two passes from any target under 2 s; then the pass is taken as it is.
            Assert.InRange(demuxer.LastSeekProbePasses, 1, 2);
            Assert.Equal(keys[0], FirstKeyframe(demuxer, video).Timestamp);
        }
    }

    [FfmpegFact]
    public void Packets_after_the_landing_are_complete_across_the_replay()
    {
        var baseline = LongGopBaseline.Value;
        using var source = new FileByteSource(SyntheticClips.H264LongGopTs());
        using var demuxer = MediaDemuxer.Open(source);
        int video = VideoIndex(demuxer);
        int audio = Assert.Single(demuxer.Streams, s => s.Kind == StreamKind.Audio).Index;
        int subtitle = Assert.Single(demuxer.Streams, s => s.Kind == StreamKind.Subtitle).Index;
        var keys = Keyframes(video);

        // Between the 3rd and 4th keyframes, nearer the 4th: the first passes find the 4th, so a later pass is accepted
        // and its packets are replayed (the dropped passes' packets must not show up).
        var target = keys[3] - TimeSpan.FromSeconds(1.4);
        GuardedSeek(demuxer, target);
        Assert.True(demuxer.LastSeekProbePasses >= 2, $"only {demuxer.LastSeekProbePasses} pass(es): no pass was dropped");
        int replayed = demuxer.KeptCount;

        var read = ReadAll(demuxer);
        Assert.True(replayed > 0 && replayed <= read.Count);

        // The replayed packets run up to and including the keyframe the probe stopped at, and hold every stream.
        var replay = read.Take(replayed).ToList();
        Assert.Equal((video, keys[2], true), (replay[^1].StreamIndex, replay[^1].Timestamp, replay[^1].IsKeyframe));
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
            Assert.True(start >= 0, $"stream {stream}: the first packet after the seek ({actual[0].Timestamp}) is not in the straight read");
            Assert.Equal(expected.Skip(start), actual);
        }
    }

    [FfmpegFact]
    public void An_interrupt_during_the_probe_read_throws_and_needs_a_seek()
    {
        var path = SyntheticClips.H264LongGopTs();
        List<DemuxPacket> clean;
        TimeSpan target;
        using (var plain = new FileByteSource(path))
        using (var reference = MediaDemuxer.Open(plain))
        {
            var keys = Keyframes(VideoIndex(reference));
            target = keys[3] - TimeSpan.FromSeconds(1.4);
            reference.Seek(target);
            clean = ReadAll(reference);
        }

        foreach (int interruptedPass in new[] { 1, 2 })
        {
            using var readAhead = new ReadAheadSource(new FileByteSource(path), 64 * 1024);
            using var demuxer = MediaDemuxer.Open(readAhead);
            Assert.True(demuxer.TryReadPacket(out _));

            // After the pass's av_seek_frame (its binary search done), so the sticky interrupt ends the probe's own read.
            int passesSeen = 0;
            demuxer.AfterSeekPass = pass =>
            {
                passesSeen = pass;
                if (pass == interruptedPass) readAhead.InterruptRead();
            };
            Assert.Throws<ReadInterruptedException>(() => demuxer.Seek(target));
            Assert.Equal(interruptedPass, passesSeen);
            Assert.Equal(0, demuxer.KeptCount);

            // Nothing is served until a seek succeeds: no kept packet, no false end of stream.
            Assert.Throws<ReadInterruptedException>(() => demuxer.TryReadPacket(out _));
            Assert.Throws<ReadInterruptedException>(() => demuxer.TryReadPacket(out _));

            demuxer.AfterSeekPass = null;
            readAhead.ClearInterrupt();
            demuxer.Seek(target);
            Assert.Equal(clean.Select(Key), ReadAll(demuxer).Select(Key));
        }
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
        using var source = new FileByteSource(SyntheticClips.H264LongGopTs());
        using var demuxer = MediaDemuxer.Open(source);
        int video = VideoIndex(demuxer);
        var keys = Keyframes(video);
        demuxer.SeekProbeLimitBytes = 1;

        GuardedSeek(demuxer, keys[3] - TimeSpan.FromSeconds(1.4));

        // One pass, taken as it is: today's landing, on the next keyframe.
        Assert.Equal(1, demuxer.LastSeekProbePasses);
        Assert.Equal(keys[3], FirstKeyframe(demuxer, video).Timestamp);
    }

    [FfmpegFact]
    public void The_probe_stops_after_six_passes()
    {
        // One keyframe, at the start: every pass from the end steps back without meeting one, and p stays above 0.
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
            keys = Keyframes(video);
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
}
