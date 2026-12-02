using FFmpeg.AutoGen;
using Marquee.Core.Demux;
using Marquee.Core.IO;
using Marquee.Core.Tests.Fixtures;
using Marquee.Core.Tests.IO;

namespace Marquee.Core.Tests.Demux;

public class MediaDemuxerTests
{
    private static List<DemuxPacket> ReadAll(MediaDemuxer demuxer)
    {
        var packets = new List<DemuxPacket>();
        while (demuxer.TryReadPacket(out var packet)) packets.Add(packet);
        return packets;
    }

    [FfmpegFact]
    public void Lists_streams_with_languages_and_flags()
    {
        using var source = new FileByteSource(SyntheticClips.HevcEac3Mkv());
        using var demuxer = MediaDemuxer.Open(source);

        Assert.Equal(4, demuxer.Streams.Count);
        Assert.InRange(demuxer.Duration.TotalSeconds, 7.9, 8.1);

        var video = demuxer.Streams[0];
        Assert.Equal(0, video.Index);
        Assert.Equal(StreamKind.Video, video.Kind);
        Assert.Equal("hevc", video.CodecName);
        Assert.Equal(320, video.Width);
        Assert.Equal(240, video.Height);
        Assert.Equal(24.0, video.FrameRate, 3);
        Assert.NotEmpty(video.ExtraData);
        Assert.Null(video.Dovi);

        var eac3 = demuxer.Streams[1];
        Assert.Equal(StreamKind.Audio, eac3.Kind);
        Assert.Equal("eac3", eac3.CodecName);
        Assert.Equal(6, eac3.Channels);
        Assert.Equal(0x60FUL, eac3.ChannelLayoutMask); // 5.1(side): FL FR FC LFE SL SR
        Assert.Equal(48000, eac3.SampleRate);
        Assert.Equal("eng", eac3.Language);
        Assert.True(eac3.IsDefault);
        Assert.False(eac3.IsForced);

        var ac3 = demuxer.Streams[2];
        Assert.Equal(StreamKind.Audio, ac3.Kind);
        Assert.Equal("ac3", ac3.CodecName);
        Assert.Equal(2, ac3.Channels);
        Assert.Equal("rus", ac3.Language);
        Assert.False(ac3.IsDefault);

        var subs = demuxer.Streams[3];
        Assert.Equal(StreamKind.Subtitle, subs.Kind);
        Assert.Equal("subrip", subs.CodecName);
        Assert.Equal("spa", subs.Language);
        Assert.True(subs.IsForced);
        Assert.False(subs.IsCommentary);
    }

    [FfmpegFact]
    public void Lists_multi_language_tracks_with_titles_and_flags()
    {
        using var source = new FileByteSource(SyntheticClips.MultiLanguageMkv());
        using var demuxer = MediaDemuxer.Open(source);

        Assert.Equal(9, demuxer.Streams.Count);
        Assert.Equal(StreamKind.Video, demuxer.Streams[0].Kind);

        (string Codec, int Channels, string Lang, string? Title, bool Default)[] audio =
        [
            ("ac3", 2, "rus", null, true),
            ("ac3", 6, "rus", null, false),
            ("eac3", 6, "eng", null, false),
            ("aac", 2, "eng", "Director's Commentary", false),
        ];
        for (var i = 0; i < audio.Length; i++)
        {
            var a = demuxer.Streams[1 + i];
            Assert.Equal(StreamKind.Audio, a.Kind);
            Assert.Equal(audio[i].Codec, a.CodecName);
            Assert.Equal(audio[i].Channels, a.Channels);
            Assert.Equal(audio[i].Lang, a.Language);
            Assert.Equal(audio[i].Title, a.Title);
            Assert.Equal(audio[i].Default, a.IsDefault);
            Assert.False(a.IsForced);
        }

        (string Codec, string Lang, string? Title, bool Forced)[] subs =
        [
            ("subrip", "eng", null, false),
            ("subrip", "eng", "English SDH", false),
            ("ass", "eng", null, true),
            ("subrip", "rus", null, false),
        ];
        for (var i = 0; i < subs.Length; i++)
        {
            var s = demuxer.Streams[5 + i];
            Assert.Equal(StreamKind.Subtitle, s.Kind);
            Assert.Equal(subs[i].Codec, s.CodecName);
            Assert.Equal(subs[i].Lang, s.Language);
            Assert.Equal(subs[i].Title, s.Title);
            Assert.Equal(subs[i].Forced, s.IsForced);
        }

        for (var ordinal = 0; ordinal < 4; ordinal++)
        {
            var cues = SyntheticClips.MultiLanguageCues(ordinal);
            Assert.Equal(3, cues.Count);
            Assert.Equal(TimeSpan.FromSeconds(1), cues[0].Start);
            Assert.Equal(TimeSpan.FromSeconds(6), cues[2].End);
        }
    }

    [FfmpegFact]
    public void Lists_mov_text_and_image_subtitle_tracks()
    {
        using (var source = new FileByteSource(SyntheticClips.H264MovTextMp4()))
        using (var demuxer = MediaDemuxer.Open(source))
        {
            var sub = Assert.Single(demuxer.Streams, s => s.Kind == StreamKind.Subtitle);
            Assert.Equal("mov_text", sub.CodecName);
            Assert.Equal("eng", sub.Language);
        }

        using (var source = new FileByteSource(SyntheticClips.PgsOnlyMkv()))
        using (var demuxer = MediaDemuxer.Open(source))
        {
            var sub = Assert.Single(demuxer.Streams, s => s.Kind == StreamKind.Subtitle);
            Assert.Equal("hdmv_pgs_subtitle", sub.CodecName);

            // The cue is carried at 1 s (show) and 2 s (clear), not shifted to 0.
            var first = ReadAll(demuxer).First(p => p.StreamIndex == sub.Index);
            Assert.Equal(TimeSpan.FromSeconds(1), first.Timestamp);
        }
    }

    [FfmpegFact]
    public void First_video_packet_is_keyframe_and_timestamps_increase()
    {
        using var source = new FileByteSource(SyntheticClips.HevcEac3Mkv());
        using var demuxer = MediaDemuxer.Open(source);

        var packets = ReadAll(demuxer);
        var video = packets.Where(p => p.StreamIndex == 0).ToList();
        var audio = packets.Where(p => p.StreamIndex == 1).ToList();

        Assert.NotEmpty(video);
        Assert.True(video[0].IsKeyframe);
        Assert.Equal(TimeSpan.Zero, video[0].Timestamp);
        Assert.NotEmpty(video[0].Data);
        for (int i = 1; i < video.Count; i++)
            Assert.True(video[i].Timestamp > video[i - 1].Timestamp, $"video packet {i} did not advance");

        Assert.NotEmpty(audio);
        for (int i = 1; i < audio.Count; i++)
            Assert.True(audio[i].Timestamp > audio[i - 1].Timestamp, $"audio packet {i} did not advance");
    }

    [FfmpegFact]
    public void Inactive_streams_return_no_packets()
    {
        using var source = new FileByteSource(SyntheticClips.ManyTracksMkv());
        using var demuxer = MediaDemuxer.Open(source);

        // Includes the packets find_stream_info buffered while probing all 13 streams.
        demuxer.SetActiveStreams(new HashSet<int> { 0, 4 });
        var indices = ReadAll(demuxer).Select(p => p.StreamIndex).Distinct().Order().ToArray();

        Assert.Equal([0, 4], indices);
    }

    [FfmpegFact]
    public void Cover_attachment_is_flagged_as_attached_picture()
    {
        using var source = new FileByteSource(SyntheticClips.AudioWithCoverMkv());
        using var demuxer = MediaDemuxer.Open(source);

        var cover = Assert.Single(demuxer.Streams, s => s.Kind == StreamKind.Video);
        Assert.True(cover.IsAttachedPicture);
        Assert.False(Assert.Single(demuxer.Streams, s => s.Kind == StreamKind.Audio).IsAttachedPicture);
    }

    [FfmpegFact]
    public void SetActiveStreams_rejects_unknown_indices()
    {
        using var source = new FileByteSource(SyntheticClips.HevcEac3Mkv());
        using var demuxer = MediaDemuxer.Open(source);

        Assert.Throws<ArgumentOutOfRangeException>(() => demuxer.SetActiveStreams(new HashSet<int> { 0, 4 }));
    }

    [FfmpegFact]
    public void Seek_lands_on_keyframe_at_or_before_target()
    {
        using var source = new FileByteSource(SyntheticClips.HevcEac3Mkv());
        using var demuxer = MediaDemuxer.Open(source);

        var target = TimeSpan.FromSeconds(5.3);
        demuxer.Seek(target);

        DemuxPacket? firstVideo = null;
        while (demuxer.TryReadPacket(out var packet))
        {
            if (packet.StreamIndex != 0) continue;
            firstVideo = packet;
            break;
        }

        Assert.NotNull(firstVideo);
        Assert.True(firstVideo.IsKeyframe);
        Assert.InRange(firstVideo.Timestamp, TimeSpan.FromSeconds(4), target);
    }

    [FfmpegFact]
    public void Seek_clamps_a_negative_target_to_zero()
    {
        foreach (var path in new[] { SyntheticClips.HevcEac3Mkv(), SyntheticClips.H264AacMp4(), SyntheticClips.HevcAacTs() })
        {
            using var source = new FileByteSource(path);
            using var demuxer = MediaDemuxer.Open(source);
            for (int i = 0; i < 30; i++) Assert.True(demuxer.TryReadPacket(out _));

            demuxer.Seek(TimeSpan.FromSeconds(-5));

            Assert.True(demuxer.TryReadPacket(out var packet), Path.GetFileName(path));
            Assert.True(packet.Timestamp < TimeSpan.FromSeconds(2), $"{Path.GetFileName(path)}: first packet at {packet.Timestamp}");
        }
    }

    [FfmpegFact]
    public void Reads_mp4_too()
    {
        using var source = new FileByteSource(SyntheticClips.H264AacMp4());
        using var demuxer = MediaDemuxer.Open(source);

        var video = Assert.Single(demuxer.Streams, s => s.Kind == StreamKind.Video);
        var audio = Assert.Single(demuxer.Streams, s => s.Kind == StreamKind.Audio);
        Assert.Equal("h264", video.CodecName);
        Assert.Equal("aac", audio.CodecName);
        Assert.Equal(2, audio.Channels);

        var packets = ReadAll(demuxer);
        Assert.Contains(packets, p => p.StreamIndex == video.Index);
        Assert.Contains(packets, p => p.StreamIndex == audio.Index);
        Assert.True(packets.First(p => p.StreamIndex == video.Index).IsKeyframe);
    }

    [FfmpegFact]
    public void Reads_to_eof_returns_false()
    {
        using var source = new FileByteSource(SyntheticClips.Eac3OnlyMkv());
        using var demuxer = MediaDemuxer.Open(source);

        var eac3 = Assert.Single(demuxer.Streams);
        Assert.Equal("eac3", eac3.CodecName);

        var packets = ReadAll(demuxer);
        Assert.NotEmpty(packets);
        Assert.InRange(packets[^1].Timestamp.TotalSeconds, 7.5, 8.1);

        Assert.False(demuxer.TryReadPacket(out _));
        Assert.False(demuxer.TryReadPacket(out _));
    }

    [Fact]
    public void Missing_pts_falls_back_to_dts()
    {
        var timeBase = new AVRational { num = 1, den = 48000 };

        Assert.Equal(TimeSpan.FromSeconds(1), MediaDemuxer.ResolveTimestamp(ffmpeg.AV_NOPTS_VALUE, dts: 48000, timeBase));
        Assert.Equal(TimeSpan.FromSeconds(0.5), MediaDemuxer.ResolveTimestamp(24000, dts: 0, timeBase));
        Assert.Null(MediaDemuxer.ResolveTimestamp(ffmpeg.AV_NOPTS_VALUE, ffmpeg.AV_NOPTS_VALUE, timeBase));

        // A packet with neither timestamp is skipped (no packet produced).
        Assert.Null(MediaDemuxer.CreatePacket(1, [1, 2, 3], ffmpeg.AV_NOPTS_VALUE, ffmpeg.AV_NOPTS_VALUE, 0, true, timeBase));

        var fromDts = MediaDemuxer.CreatePacket(1, [1, 2, 3], ffmpeg.AV_NOPTS_VALUE, 48000, 1536, true, timeBase);
        Assert.NotNull(fromDts);
        Assert.Equal(TimeSpan.FromSeconds(1), fromDts.Timestamp);
        Assert.Equal(TimeSpan.FromSeconds(1), fromDts.DecodeTimestamp);
        Assert.Equal(TimeSpan.FromSeconds(1536.0 / 48000), fromDts.Duration);
    }

    [FfmpegFact]
    public void Source_failure_surfaces_as_SourceFailedException()
    {
        var path = SyntheticClips.HevcEac3Mkv();

        using (var failing = new FlakySource(new FileByteSource(path)) { Fail = true })
            Assert.Throws<SourceFailedException>(() => MediaDemuxer.Open(failing));

        using var source = new FlakySource(new FileByteSource(path));
        using var demuxer = MediaDemuxer.Open(source);
        source.Fail = true;
        Assert.Throws<SourceFailedException>(() => ReadAll(demuxer));
    }

    [FfmpegFact]
    public void Unknown_length_still_opens_and_reads()
    {
        using var source = new FlakySource(new FileByteSource(SyntheticClips.Eac3OnlyMkv())) { HideLength = true };
        using var demuxer = MediaDemuxer.Open(source);

        Assert.Single(demuxer.Streams);
        Assert.NotEmpty(ReadAll(demuxer));
    }

    [FfmpegFact]
    public void Seek_failure_while_reading_surfaces_as_SourceFailedException()
    {
        // The mov demuxer's seek only moves its sample cursor; the next av_read_frame then seeks the I/O
        // back to that sample's byte offset, through the AVIO seek callback, which fails here.
        using var source = new FlakySource(new FileByteSource(SyntheticClips.H264AacMp4()));
        using var demuxer = MediaDemuxer.Open(source);
        Assert.NotEmpty(ReadAll(demuxer));

        source.FailSeek = true;
        demuxer.Seek(TimeSpan.FromSeconds(1));

        Assert.Throws<SourceFailedException>(() => ReadAll(demuxer));
        Assert.True(source.SeekAttempts > 0, "the read never reached the source's Seek");
    }

    [FfmpegFact]
    public void Nested_opens_never_reach_ffmpeg_protocols()
    {
        // A concat playlist pointing at a real clip, by a relative name next to the working directory.
        // If FFmpeg could open files itself, this would demux the clip; it must fail instead.
        var name = $"marquee-nested-{Guid.NewGuid():N}.mkv";
        var nested = Path.Combine(Environment.CurrentDirectory, name);
        File.Copy(SyntheticClips.HevcEac3Mkv(), nested);
        try
        {
            using var source = new MemoryByteSource(System.Text.Encoding.ASCII.GetBytes($"ffconcat version 1.0\nfile {name}\n"));
            var opened = Record.Exception(() =>
            {
                using var demuxer = MediaDemuxer.Open(source);
                Assert.Empty(ReadAll(demuxer));
            });
            Assert.IsType<InvalidDataException>(opened);
        }
        finally
        {
            File.Delete(nested);
        }
    }

    [FfmpegFact]
    public void Demuxer_recovers_after_an_interrupted_read()
    {
        var path = SyntheticClips.HevcEac3Mkv();
        long length = new FileInfo(path).Length;

        // Baseline: the same Seek(0) + read to the end, with no stall and no interrupt.
        List<DemuxPacket> expected;
        using (var plain = new FileByteSource(path))
        using (var reference = MediaDemuxer.Open(plain))
        {
            reference.Seek(TimeSpan.Zero);
            expected = ReadAll(reference);
        }

        // Both interrupt layers: a consumer Read blocked in the read-ahead (the pump's case), and a producer read
        // blocked in a stalled inner source (abandoned by the out-of-window seek).
        var stalling = new StallingSource(new FileByteSource(path));
        var readAhead = new ReadAheadSource(stalling, 64 * 1024);
        MediaDemuxer? demuxer = null;
        var background = new List<Task>();
        try
        {
            demuxer = MediaDemuxer.Open(readAhead);
            demuxer.Seek(TimeSpan.Zero); // matroska parses its cues (at the file's end) on the first seek: do it now
            stalling.StallFrom = length / 2; // persistent: every read past the middle blocks until interrupted
            var opened = demuxer;
            var reading = Task.Run(() => ReadAll(opened));
            background.Add(reading);
            Guard.WaitUntil(() => stalling.IsStalled && readAhead.IsReadInProgress, "the demuxer blocking on the stall");

            // The stall is never lifted here, so only the interrupt can end the blocked read.
            readAhead.InterruptRead();
            Guard.Completed(reading, "interrupting TryReadPacket");
            Assert.IsType<ReadInterruptedException>(reading.Exception?.InnerException);
            Assert.False(demuxer.IoAtEndOrFailed, "the interrupt left the AVIO context at EOF or failed");

            // Reading on without a seek must never turn into a false EOF (matroska's resync can mark itself done): it
            // keeps reporting the interrupt, without touching the source, until a Seek.
            for (int i = 0; i < 2; i++)
            {
                var again = Task.Run(() => opened.TryReadPacket(out _));
                background.Add(again);
                Guard.Completed(again, "TryReadPacket without a seek");
                Assert.IsType<ReadInterruptedException>(again.Exception?.InnerException);
            }

            // Seek back while the stall persists, as the pump will (clear any stale interrupt, then seek): no sticky pb
            // error or EOF, the packets before the stall read normally.
            readAhead.ClearInterrupt();
            demuxer.Seek(TimeSpan.Zero);
            var replayed = new List<DemuxPacket>();
            for (int i = 0; i < 20; i++)
            {
                Assert.True(demuxer.TryReadPacket(out var packet), $"packet {i} after the seek");
                replayed.Add(packet);
            }

            // Lift the stall: the rest reads to the normal end, identical to the baseline.
            stalling.Lift();
            replayed.AddRange(ReadAll(demuxer));
            Assert.Equal(
                expected.Select(p => (p.StreamIndex, p.Timestamp, p.Data.Length)),
                replayed.Select(p => (p.StreamIndex, p.Timestamp, p.Data.Length)));
            Assert.False(demuxer.TryReadPacket(out _));
        }
        finally
        {
            // If a regression leaves TryReadPacket blocked, abort it before the demuxer is freed under it.
            if (background.Any(t => !t.IsCompleted))
            {
                readAhead.Dispose();
                Task.WaitAny([Task.WhenAll(background)], Guard.HangGuard);
            }

            demuxer?.Dispose();
            readAhead.Dispose();
        }
    }

    [FfmpegFact]
    public void Interrupted_seek_keeps_the_demuxer_waiting_for_a_seek()
    {
        // MPEG-TS seeks by binary search over timestamps, so av_seek_frame reads; a pending (sticky) interrupt ends it.
        using var readAhead = new ReadAheadSource(new FileByteSource(SyntheticClips.HevcAacTs()), 64 * 1024);
        using var demuxer = MediaDemuxer.Open(readAhead);
        Assert.True(demuxer.TryReadPacket(out _));

        readAhead.InterruptRead();
        Assert.Throws<ReadInterruptedException>(() => demuxer.Seek(TimeSpan.FromSeconds(4)));

        // The failed seek did not count as the seek the demuxer needs.
        Assert.Throws<ReadInterruptedException>(() => demuxer.TryReadPacket(out _));

        // The clip's keyframes are 2 s apart from about 1.4 s, so the seek's probe takes the pass from 2 s (one step back
        // from 4 s): it starts just before 2 s and reaches the keyframe at about 3.4 s.
        demuxer.Seek(TimeSpan.FromSeconds(4));
        Assert.True(demuxer.TryReadPacket(out var packet));
        Assert.InRange(packet.Timestamp, TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(4));
    }

    private static List<(int Stream, TimeSpan Timestamp, int Length)> Keys(IEnumerable<DemuxPacket> packets) =>
        packets.Select(p => (p.StreamIndex, p.Timestamp, p.Data.Length)).ToList();

    /// <summary>Every packet of the TS clip, read straight through by a fresh demuxer (no peek).</summary>
    private static List<DemuxPacket> TsBaseline(bool seekable = true)
    {
        IByteSource file = new FileByteSource(SyntheticClips.HevcAacTs());
        using var source = seekable ? file : new Playback.NonSeekableSource(file);
        using var demuxer = MediaDemuxer.Open(source);
        return ReadAll(demuxer);
    }

    [FfmpegFact]
    public void PeekFirstPacket_returns_the_first_aac_packet_and_every_packet_is_still_read_once_in_order()
    {
        var baseline = TsBaseline();
        using var source = new FileByteSource(SyntheticClips.HevcAacTs());
        using var demuxer = MediaDemuxer.Open(source);
        var aac = Assert.Single(demuxer.Streams, s => s.CodecName == "aac");

        var peeked = demuxer.PeekFirstPacket(aac.Index);

        Assert.NotNull(peeked);
        Assert.Equal(baseline.First(p => p.StreamIndex == aac.Index).Data, peeked);
        Assert.True(Marquee.Core.Audio.AudioRouter.IsAdts(peeked), "FFmpeg's MPEG-TS AAC packets keep their ADTS headers");

        // A second peek of the same stream finds the kept packet; it reads nothing more.
        Assert.Equal(peeked, demuxer.PeekFirstPacket(aac.Index));

        Assert.Equal(Keys(baseline), Keys(ReadAll(demuxer)));
        Assert.False(demuxer.TryReadPacket(out _));
    }

    [FfmpegFact]
    public void A_seek_drops_the_peeked_packets()
    {
        List<DemuxPacket> afterSeek, afterMidSeek;
        using (var plain = new FileByteSource(SyntheticClips.HevcAacTs()))
        using (var reference = MediaDemuxer.Open(plain))
        {
            reference.Seek(TimeSpan.Zero);
            afterSeek = ReadAll(reference);
            reference.Seek(TimeSpan.FromSeconds(4));
            afterMidSeek = ReadAll(reference);
        }

        using var source = new FileByteSource(SyntheticClips.HevcAacTs());
        using (var demuxer = MediaDemuxer.Open(source))
        {
            var aac = Assert.Single(demuxer.Streams, s => s.CodecName == "aac");
            Assert.NotNull(demuxer.PeekFirstPacket(aac.Index));

            // Kept packets replayed after the seek would show up twice.
            demuxer.Seek(TimeSpan.Zero);
            Assert.Equal(Keys(afterSeek), Keys(ReadAll(demuxer)));
        }

        source.Seek(0);
        using (var demuxer = MediaDemuxer.Open(source))
        {
            var aac = Assert.Single(demuxer.Streams, s => s.CodecName == "aac");
            Assert.NotNull(demuxer.PeekFirstPacket(aac.Index));

            // The first packet is the demuxer's after the seek (its probe's pass from 2 s, one step back from 4 s, starts
            // just before 2 s), not a kept one from the start (about 1.4 s).
            demuxer.Seek(TimeSpan.FromSeconds(4));
            var read = ReadAll(demuxer);
            Assert.InRange(read[0].Timestamp, TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(4));
            Assert.Equal(Keys(afterMidSeek), Keys(read));
        }
    }

    [FfmpegFact]
    public void Peeked_packets_of_a_stream_turned_off_are_skipped()
    {
        var baseline = TsBaseline();
        using var source = new FileByteSource(SyntheticClips.HevcAacTs());
        using var demuxer = MediaDemuxer.Open(source);
        var video = Assert.Single(demuxer.Streams, s => s.Kind == StreamKind.Video);
        var aac = Assert.Single(demuxer.Streams, s => s.CodecName == "aac");
        Assert.Equal(video.Index, baseline[0].StreamIndex); // so the peek keeps video packets ahead of the audio one

        Assert.NotNull(demuxer.PeekFirstPacket(aac.Index));
        demuxer.SetActiveStreams(new HashSet<int> { aac.Index });

        Assert.Equal(Keys(baseline.Where(p => p.StreamIndex == aac.Index)), Keys(ReadAll(demuxer)));
    }

    [FfmpegFact]
    public void A_peek_on_a_non_seekable_source_replays_the_same_packets()
    {
        // FFmpeg can't rewind a forward-only source after probing, so its packets can differ from a seekable read's: the
        // baseline is a forward-only read without a peek.
        var baseline = TsBaseline(seekable: false);
        using var source = new Playback.NonSeekableSource(new FileByteSource(SyntheticClips.HevcAacTs()));
        using var demuxer = MediaDemuxer.Open(source);
        var aac = Assert.Single(demuxer.Streams, s => s.CodecName == "aac");

        var peeked = demuxer.PeekFirstPacket(aac.Index);

        Assert.NotNull(peeked);
        Assert.True(Marquee.Core.Audio.AudioRouter.IsAdts(peeked));
        Assert.Equal(baseline.First(p => p.StreamIndex == aac.Index).Data, peeked);
        Assert.Equal(Keys(baseline), Keys(ReadAll(demuxer)));
    }

    [FfmpegFact]
    public void The_peek_stops_at_its_byte_limit()
    {
        var baseline = TsBaseline();
        using var source = new FileByteSource(SyntheticClips.HevcAacTs());
        using var demuxer = MediaDemuxer.Open(source);
        var video = Assert.Single(demuxer.Streams, s => s.Kind == StreamKind.Video);
        var aac = Assert.Single(demuxer.Streams, s => s.CodecName == "aac");
        Assert.Equal(video.Index, baseline[0].StreamIndex); // the first packet is video, so one byte is past the limit

        Assert.Null(demuxer.PeekFirstPacket(aac.Index, maxBytes: 1));
        Assert.Null(demuxer.PeekFirstPacket(aac.Index, maxBytes: 1)); // the kept bytes count: no more reading

        Assert.Equal(Keys(baseline), Keys(ReadAll(demuxer)));
    }

    [FfmpegFact]
    public void A_failed_seek_drops_the_peeked_packets_too()
    {
        // The peek keeps the video packets ahead of the first AAC packet. A seek that fails must not leave them to be served
        // after it: they were read from the old position.
        var baseline = TsBaseline();
        using var source = new FlakySource(new FileByteSource(SyntheticClips.HevcAacTs()));
        using var demuxer = MediaDemuxer.Open(source);
        var aac = Assert.Single(demuxer.Streams, s => s.CodecName == "aac");
        Assert.NotNull(demuxer.PeekFirstPacket(aac.Index));
        Assert.NotEqual(aac.Index, baseline[0].StreamIndex); // so a kept packet is ahead of the AAC one

        source.FailSeek = true;
        Assert.ThrowsAny<Exception>(() => demuxer.Seek(TimeSpan.FromSeconds(4)));
        Assert.True(source.SeekAttempts > 0, "the seek never reached the source's Seek");

        DemuxPacket? served = null;
        var error = Record.Exception(() => { if (demuxer.TryReadPacket(out var p)) served = p; });
        Assert.True(error is not null || served is not null, "no packet and no error after the failed seek");
        if (served is not null) Assert.NotEqual(Keys([baseline[0]]), Keys([served]));
    }

    [Fact]
    public void Parses_dovi_configuration_record()
    {
        // AVDOVIDecoderConfigurationRecord: version major, minor, profile, level, rpu, el, bl, bl_compat_id.
        byte[] record = [1, 0, 8, 6, 1, 0, 1, 1];
        Assert.Equal(new DoviConfig(8, 6, 1, RpuPresent: true, ElPresent: false), MediaDemuxer.ParseDovi(record));

        Assert.Null(MediaDemuxer.ParseDovi([1, 0, 8, 6, 1, 0, 1]));
    }

    /// <summary>Wraps a source; can hide its length or fail every Read or Seek with SourceFailedException.</summary>
    private sealed class FlakySource(IByteSource inner) : IByteSource
    {
        public bool Fail { get; set; }
        public bool FailSeek { get; set; }
        public bool HideLength { get; init; }

        public long Length => HideLength ? -1 : inner.Length;
        public bool CanSeek => inner.CanSeek;
        public long Position => inner.Position;

        public int Read(Span<byte> buffer) =>
            Fail ? throw new SourceFailedException("simulated permanent failure") : inner.Read(buffer);

        public int SeekAttempts { get; private set; }

        public long Seek(long offset)
        {
            if (!FailSeek) return inner.Seek(offset);
            SeekAttempts++;
            throw new SourceFailedException("simulated seek failure");
        }

        public void InterruptRead() => inner.InterruptRead();

        public void ClearInterrupt() => inner.ClearInterrupt();

        public void Dispose() => inner.Dispose();
    }

    /// <summary>
    /// Wraps a source; every Read at or past <see cref="StallFrom"/> blocks (like a server that stopped sending) until
    /// <see cref="InterruptRead"/> (throws <see cref="ReadInterruptedException"/>), <see cref="Lift"/> (reads on) or
    /// Dispose. Only a read that is blocked right now can be interrupted.
    /// </summary>
    private sealed class StallingSource(IByteSource inner) : IByteSource
    {
        private readonly object _sync = new();
        private long _stallFrom = long.MaxValue;
        private bool _stalled;
        private bool _interruptPending;
        private bool _lifted;
        private bool _disposed;

        public long StallFrom
        {
            get { lock (_sync) return _stallFrom; }
            set { lock (_sync) _stallFrom = value; }
        }

        public bool IsStalled
        {
            get { lock (_sync) return _stalled; }
        }

        public long Length => inner.Length;
        public bool CanSeek => inner.CanSeek;
        public long Position => inner.Position;

        public int Read(Span<byte> buffer)
        {
            lock (_sync)
            {
                long remaining = _stallFrom - inner.Position;
                if (!_lifted && remaining <= 0)
                {
                    _stalled = true;
                    try
                    {
                        while (!_lifted)
                        {
                            ObjectDisposedException.ThrowIf(_disposed, this);
                            if (_interruptPending)
                            {
                                _interruptPending = false;
                                throw new ReadInterruptedException();
                            }

                            Monitor.Wait(_sync);
                        }
                    }
                    finally
                    {
                        _stalled = false;
                    }
                }
                else if (!_lifted && remaining < buffer.Length)
                {
                    buffer = buffer[..(int)remaining];
                }
            }

            return inner.Read(buffer);
        }

        public long Seek(long offset) => inner.Seek(offset);

        public void InterruptRead()
        {
            lock (_sync)
            {
                if (_stalled)
                {
                    _interruptPending = true;
                    Monitor.PulseAll(_sync);
                }
            }
        }

        public void Lift()
        {
            lock (_sync)
            {
                _lifted = true;
                Monitor.PulseAll(_sync);
            }
        }

        public void Dispose()
        {
            lock (_sync)
            {
                _disposed = true;
                Monitor.PulseAll(_sync);
            }

            inner.Dispose();
        }
    }
}
