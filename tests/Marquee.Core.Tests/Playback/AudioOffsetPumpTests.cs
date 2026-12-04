using System.Collections.Concurrent;
using Marquee.Core.Demux;
using Marquee.Core.Playback;
using Marquee.Core.Tests.IO;
using static Marquee.Core.Tests.Playback.PacketPumpTests;

namespace Marquee.Core.Tests.Playback;

/// <summary>
/// M9 (spec A3): the audio offset is a shift of audio sample times in the pump, bound to a generation. A change is only
/// wanted until the next requested seek's generation bump binds it; the shift runs on the pump thread right after the audio
/// lane's conversion, so the seek gate's cut and the PCM trim work on shifted times. Video and sinks never move. Every
/// timestamp here is exact: video frames of 40 ms (a keyframe every 2 s), audio frames of 32 ms, each packet with a decode
/// time equal to its presentation time.
/// </summary>
public class AudioOffsetPumpTests
{
    // As PacketPumpTests' (named here: a namespace Marquee.Core.Tests.Audio would win over the static import).
    private const int Video = PacketPumpTests.Video, Audio = PacketPumpTests.Audio, OtherAudio = PacketPumpTests.OtherAudio;
    private static readonly TimeSpan Wait = Guard.HangGuard;
    private static readonly TimeSpan Minus150 = TimeSpan.FromMilliseconds(-150);
    private static readonly TimeSpan Plus200 = TimeSpan.FromMilliseconds(200);

    /// <summary>32 ms of mono 32-bit float PCM at 48 kHz: 1536 frames, so a whole-millisecond trim is exact.</summary>
    private const int AudioBytes = 32 * 48 * sizeof(float);

    private static TimeSpan Ms(int ms) => TimeSpan.FromMilliseconds(ms);

    /// <summary>A packet with its decode time equal to its presentation time.</summary>
    private static DemuxPacket At(int stream, int ms, int durationMs, bool keyframe, int size) =>
        new(stream, new byte[size], Ms(ms), Ms(ms), Ms(durationMs), keyframe);

    /// <summary>
    /// Video every 40 ms (a keyframe every 2 s) and audio every 32 ms (and the other audio track too, if asked) up to
    /// <paramref name="untilMs"/>, in timestamp order, video first on a tie.
    /// </summary>
    private static List<DemuxPacket> Av(int untilMs, bool otherAudio = false, bool withVideo = true)
    {
        var packets = new List<DemuxPacket>();
        if (withVideo)
            for (int ms = 0; ms < untilMs; ms += 40) packets.Add(At(Video, ms, 40, keyframe: ms % 2000 == 0, size: 100));
        for (int ms = 0; ms < untilMs; ms += 32)
        {
            packets.Add(At(Audio, ms, 32, keyframe: true, size: AudioBytes));
            if (otherAudio) packets.Add(At(OtherAudio, ms, 32, keyframe: true, size: AudioBytes));
        }
        return [.. packets.OrderBy(p => p.Timestamp).ThenBy(p => p.StreamIndex)];
    }

    /// <summary>A compressed audio lane: kept whole when it straddles a seek's start.</summary>
    private static PumpStream Compressed(int index = Audio) => Passthrough(index, 400);

    /// <summary>A PCM audio lane (mono, 48 kHz): trimmed by <see cref="MarqueeSource.TrimPcm"/>, as the source's is.</summary>
    private static PumpStream Pcm() =>
        Passthrough(Audio, 400) with { TrimStart = (s, start) => MarqueeSource.TrimPcm(s, start, 1, 48_000) };

    private static PacketPump Pump(
        TimelineReader reader, IReadOnlyList<PumpStream> streams, TimeSpan audioOffset = default, TimeSpan? openAudioCut = null,
        Action<string>? log = null, Action<TimeSpan>? seek = null, bool seekable = true) =>
        new(reader.TryRead, streams, log: log,
            seek: seekable ? seek ?? reader.Seek : null,
            interrupt: seekable ? reader.Interrupt : null,
            clearInterrupt: seekable ? reader.ClearInterrupt : null,
            audioOffset: audioOffset, openAudioCut: openAudioCut);

    /// <summary>The next <paramref name="count"/> samples of a lane for the pump's current generation.</summary>
    private static async Task<List<PumpSample>> TakeAsync(PacketPump pump, int lane, int count)
    {
        int generation = pump.Generation;
        var samples = new List<PumpSample>();
        for (int i = 0; i < count; i++)
        {
            var read = await pump.ReadAsync(lane, generation).WaitAsync(Wait);
            Assert.False(read.Stale, "a seek came in while reading");
            samples.Add(read.Sample ?? throw new InvalidOperationException($"lane {lane} ended after {i} samples"));
        }
        return samples;
    }

    /// <summary>Every sample of a lane for the pump's current generation, to its end.</summary>
    private static async Task<List<PumpSample>> TakeToEndAsync(PacketPump pump, int lane)
    {
        int generation = pump.Generation;
        var samples = new List<PumpSample>();
        while (true)
        {
            var read = await pump.ReadAsync(lane, generation).WaitAsync(Wait);
            Assert.False(read.Stale, "a seek came in while reading");
            if (read.Sample is not { } sample) return samples;
            samples.Add(sample);
        }
    }

    private static List<TimeSpan> AudioTimes(IEnumerable<DemuxPacket> packets, int from, int stream = Audio) =>
        [.. packets.Where(p => p.StreamIndex == stream && p.Timestamp >= Ms(from)).Select(p => p.Timestamp)];

    /// <summary>Shifted by <paramref name="offset"/>: presentation and decode times both, with the unshifted time kept.</summary>
    private static void AssertShifted(PumpSample s, TimeSpan offset)
    {
        Assert.True(s.StreamTimestamp is not null, $"the sample at {s.Timestamp} carries no stream time");
        Assert.Equal(s.StreamTimestamp!.Value + offset, s.Timestamp);
        Assert.Equal(s.StreamTimestamp!.Value + offset, s.DecodeTimestamp); // the packets' decode times equal their presentation times
    }

    /// <summary>Video as read: its own times, decode times and no stream time.</summary>
    private static void AssertUntouched(IEnumerable<PumpSample> video, IEnumerable<DemuxPacket> packets, int from)
    {
        var list = video.ToList();
        Assert.Equal(
            packets.Where(p => p.StreamIndex == Video && p.Timestamp >= Ms(from)).Take(list.Count).Select(p => p.Timestamp),
            list.Select(s => s.Timestamp));
        Assert.All(list, s => Assert.Null(s.StreamTimestamp));
        Assert.All(list, s => Assert.Equal(s.Timestamp, s.DecodeTimestamp));
    }

    [Fact]
    public async Task A_change_alone_changes_nothing_served()
    {
        var packets = Av(10_000);
        var reader = new TimelineReader(packets, Video);
        using var pump = Pump(reader, [VideoLane(100), Compressed()]);
        pump.SetAudioOffset(Minus150); // before the pump reads anything: every sample is converted after the change
        pump.Start();

        var audio = await TakeAsync(pump, Audio, 40);

        Assert.Equal(AudioTimes(packets, 0).Take(40), audio.Select(s => s.Timestamp));
        Assert.All(audio, s => Assert.Null(s.StreamTimestamp));
        Assert.All(audio, s => Assert.Equal(s.Timestamp, s.DecodeTimestamp));
        Assert.Equal(Minus150, pump.AudioOffsetWanted);
        Assert.Equal(TimeSpan.Zero, pump.AudioOffsetInEffect);
    }

    [Fact]
    public async Task The_next_seek_binds_the_wanted_offset()
    {
        var packets = Av(10_000);
        var reader = new TimelineReader(packets, Video);
        using var pump = Pump(reader, [VideoLane(100), Compressed()]);
        pump.Start();
        Assert.Equal(TimeSpan.Zero, (await TakeAsync(pump, Audio, 1))[0].Timestamp);

        pump.SetAudioOffset(Minus150);
        var start = await pump.SeekAsync(Ms(4100)).WaitAsync(Wait);

        Assert.Equal(Ms(4000), start);
        Assert.Equal(Minus150, pump.AudioOffsetInEffect);
        var audio = await TakeAsync(pump, Audio, 40);
        Assert.All(audio, s => AssertShifted(s, Minus150));
        // 4000 to 4096 end by the start once shifted (dropped); 4128 straddles it and is compressed (kept whole).
        Assert.Equal(AudioTimes(packets, 4128).Take(40), audio.Select(s => s.StreamTimestamp!.Value));
        AssertUntouched(await TakeAsync(pump, Video, 20), packets, 4000);
    }

    [Fact]
    public async Task A_retarget_binds_the_offset_wanted_then()
    {
        var first = Ms(10_100);
        var packets = Av(14_000);
        var reader = new TimelineReader(packets, Video);
        var hold = new SeekHold();
        using var pump = HeldSeekPump(reader, [VideoLane(100), Compressed()], hold, t =>
        {
            if (t == first) hold.Enter(); // held until the retarget's interrupt
            reader.Seek(t);
        });
        pump.Start();

        pump.SetAudioOffset(Minus150);
        var seek = pump.SeekAsync(first);
        Guard.WaitUntil(() => hold.Holding, "the seek held in its callback");
        Assert.Equal(Minus150, pump.AudioOffsetInEffect); // bound by that seek
        pump.SetAudioOffset(Plus200);
        Assert.True(pump.TryRetarget(Ms(4100)));

        Assert.Equal(Ms(4000), await seek.WaitAsync(Wait));
        Assert.Equal(Plus200, pump.AudioOffsetInEffect);
        var audio = await TakeAsync(pump, Audio, 20);
        Assert.All(audio, s => AssertShifted(s, Plus200));
        Assert.Equal(AudioTimes(packets, 4000).Take(20), audio.Select(s => s.StreamTimestamp!.Value));
        AssertUntouched(await TakeAsync(pump, Video, 10), packets, 4000);
    }

    [Fact]
    public async Task A_phantom_recovery_keeps_the_generations_offset()
    {
        var logs = new ConcurrentQueue<string>();
        var packets = Av(8_000);
        var reader = new TimelineReader(packets, Video)
        {
            BlockAt = packets.FindIndex(p => p.StreamIndex == Video && p.Timestamp == Ms(6000)), // after the seek's landing
        };
        using var pump = Pump(reader, [VideoLane(200), Compressed()], log: logs.Enqueue);
        pump.Start();
        pump.SetAudioOffset(Minus150);
        Assert.Equal(Ms(4000), await pump.SeekAsync(Ms(4100)).WaitAsync(Wait));
        int generation = pump.Generation;
        Guard.WaitUntil(() => reader.Blocked, "the reader blocking at 6 s");

        pump.SetAudioOffset(Plus200); // wanted, while the generation plays on
        reader.Interrupt(); // nobody asked for a seek: a phantom
        Guard.WaitUntil(() => reader.Seeks.Count == 2 && reader.Blocked, "the phantom re-seek, then the block again");
        reader.Release();

        var audio = await TakeToEndAsync(pump, Audio);
        Assert.Equal(generation, pump.Generation); // a phantom recovery keeps the generation
        Assert.Equal(Minus150, pump.AudioOffsetInEffect);
        Assert.Equal(Plus200, pump.AudioOffsetWanted);
        Assert.All(audio, s => AssertShifted(s, Minus150));
        Assert.Equal(AudioTimes(packets, 4128), audio.Select(s => s.StreamTimestamp!.Value)); // nothing repeated or lost
        Assert.Contains(logs, l => l.Contains("no seek pending", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_failed_seeks_resume_keeps_the_offset_it_bound()
    {
        var logs = new ConcurrentQueue<string>();
        var failing = Ms(8000);
        var packets = Av(12_000);
        var reader = new TimelineReader(packets, Video);
        PacketPump pump = null!;
        pump = Pump(reader, [VideoLane(100), Compressed()], log: logs.Enqueue, seek: t =>
        {
            if (t == failing)
            {
                pump.SetAudioOffset(Plus200); // changed after the failed seek bound -150, before its resume
                throw new IOException("the server answered 503");
            }
            reader.Seek(t);
        });
        using var _ = pump;
        pump.Start();
        Guard.WaitUntil(() => pump.IsIdle, "the pump blocked on the full video queue");
        TimeSpan served = default;
        for (int i = 0; i < 63; i++) served = (await pump.ReadAsync(Video).WaitAsync(Wait))!.Timestamp; // 0 to 2.48 s
        Assert.Equal(Ms(2480), served);

        pump.SetAudioOffset(Minus150);
        var start = await pump.SeekAsync(failing).WaitAsync(Wait);

        Assert.Equal(Ms(2000), start); // the resume seek's: the keyframe at or before what was served
        Assert.Contains(logs, l => l.Contains("staying at 00:00:02.4800000", StringComparison.Ordinal));
        Assert.Equal(Minus150, pump.AudioOffsetInEffect);
        Assert.Equal(Plus200, pump.AudioOffsetWanted);
        var audio = await TakeAsync(pump, Audio, 20);
        Assert.All(audio, s => AssertShifted(s, Minus150));
        // 2016 to 2112 end by the start once shifted; 2144 straddles it (kept whole).
        Assert.Equal(AudioTimes(packets, 2144).Take(20), audio.Select(s => s.StreamTimestamp!.Value));
    }

    [Fact]
    public async Task An_audio_switch_seek_binds_the_offset()
    {
        var packets = Av(10_000, otherAudio: true);
        var reader = new TimelineReader(packets, Video);
        using var pump = Pump(reader, [VideoLane(100), Compressed()]);
        pump.Start();
        Assert.Equal(Audio, (await TakeAsync(pump, Audio, 1))[0].StreamIndex);

        pump.ReplaceAudioLaneOnNextSeek(Compressed(OtherAudio));
        pump.SetAudioOffset(Minus150);
        Assert.Equal(Ms(4000), await pump.SeekAsync(Ms(4100)).WaitAsync(Wait));

        var audio = await TakeAsync(pump, Audio, 20); // the lane keeps its key
        Assert.All(audio, s => Assert.Equal(OtherAudio, s.StreamIndex));
        Assert.All(audio, s => AssertShifted(s, Minus150));
        Assert.Equal(AudioTimes(packets, 4128, OtherAudio).Take(20), audio.Select(s => s.StreamTimestamp!.Value));
        AssertUntouched(await TakeAsync(pump, Video, 10), packets, 4000);
    }

    [Fact]
    public async Task The_constructor_offset_is_in_effect_with_no_seek()
    {
        var packets = Av(10_000);
        var reader = new TimelineReader(packets, Video);
        using var pump = Pump(reader, [VideoLane(100), Compressed()], audioOffset: Plus200, openAudioCut: TimeSpan.Zero);
        pump.Start();

        Assert.Equal(Plus200, pump.AudioOffsetWanted);
        Assert.Equal(Plus200, pump.AudioOffsetInEffect);
        Assert.Equal(0, pump.Generation);
        var audio = await TakeAsync(pump, Audio, 40);
        Assert.All(audio, s => AssertShifted(s, Plus200));
        Assert.Equal(AudioTimes(packets, 0).Take(40), audio.Select(s => s.StreamTimestamp!.Value)); // nothing cut
        AssertUntouched(await TakeAsync(pump, Video, 10), packets, 0);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_negative_offset_after_a_seek_drops_and_trims_before_the_start(bool pcm)
    {
        var packets = Av(10_000);
        var reader = new TimelineReader(packets, Video);
        // With the floor at 0, as the source gives it: it doesn't touch a straddler above it.
        using var pump = Pump(reader, [VideoLane(100), pcm ? Pcm() : Compressed()], openAudioCut: TimeSpan.Zero);
        pump.Start();
        pump.SetAudioOffset(Minus150);

        var start = await pump.SeekAsync(Ms(4100)).WaitAsync(Wait);

        Assert.Equal(Ms(4000), start);
        var audio = await TakeAsync(pump, Audio, 10);
        // 4000, 4032, 4064 and 4096 end at or before the start once shifted: dropped. 4128 (3978 to 4010) straddles it.
        var first = audio[0];
        Assert.Equal(Minus150, first.Timestamp - first.StreamTimestamp!.Value); // also for a trimmed sample (F1)
        if (pcm)
        {
            Assert.Equal((start, Ms(4150), Ms(10)), (first.Timestamp, first.StreamTimestamp.Value, first.Duration)); // trimmed to the start
            Assert.Equal(480 * sizeof(float), first.Data.Length); // 10 ms at 48 kHz
        }
        else
        {
            Assert.Equal((Ms(3978), Ms(4128), Ms(32)), (first.Timestamp, first.StreamTimestamp.Value, first.Duration)); // kept whole
        }
        Assert.Equal(AudioTimes(packets, 4160).Take(9), audio.Skip(1).Select(s => s.StreamTimestamp!.Value));
        Assert.All(audio.Skip(1), s => AssertShifted(s, Minus150));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_negative_offset_after_a_seek_to_the_start_serves_nothing_below_the_floor(bool pcm)
    {
        // The ruling after review (spec Build notes, Task 2): shifted audio below 0 is dropped after a seek too, so a straddling
        // compressed frame that starts below the floor is dropped, not kept whole. PCM is trimmed to the start, as always.
        var packets = Av(10_000);
        var reader = new TimelineReader(packets, Video);
        using var pump = Pump(reader, [VideoLane(100), pcm ? Pcm() : Compressed()], openAudioCut: TimeSpan.Zero);
        pump.Start();
        pump.SetAudioOffset(Minus150);

        var start = await pump.SeekAsync(Ms(100)).WaitAsync(Wait);

        Assert.Equal(TimeSpan.Zero, start); // the keyframe at the very start
        var audio = await TakeAsync(pump, Audio, 10);
        // 0 to 96 end by the start once shifted; 128 (-22 to 10) straddles it, below the floor.
        if (pcm)
            Assert.Equal((TimeSpan.Zero, Ms(150)), (audio[0].Timestamp, audio[0].StreamTimestamp!.Value)); // trimmed to the start
        else
            Assert.Equal((Ms(10), Ms(160)), (audio[0].Timestamp, audio[0].StreamTimestamp!.Value)); // the straddler was dropped
        Assert.All(audio, s => Assert.True(s.Timestamp >= TimeSpan.Zero, $"audio served at {s.Timestamp}, below 0"));
        Assert.All(audio, s => Assert.Equal(Minus150, s.Timestamp - s.StreamTimestamp!.Value));
    }

    [Fact]
    public async Task With_no_offset_audio_below_the_floor_is_served_as_before()
    {
        // Δa = 0 is unchanged: the floor applies only to a shifted generation. A compressed frame at -10 ms (as MP4 priming
        // can give) passes at open, and after a seek to the start it straddles the start and is kept whole.
        var packets = new List<DemuxPacket> { At(Audio, -10, 32, keyframe: true, size: AudioBytes) };
        packets.AddRange(Av(10_000));
        var reader = new TimelineReader(packets, Video) { LandEarlyBy = 1 }; // the seek lands on the -10 ms frame
        using var pump = Pump(reader, [VideoLane(100), Compressed()], openAudioCut: TimeSpan.Zero);
        pump.Start();

        var opening = (await TakeAsync(pump, Audio, 1))[0];
        Assert.Equal((Ms(-10), (TimeSpan?)null), (opening.Timestamp, opening.StreamTimestamp));

        Assert.Equal(TimeSpan.Zero, await pump.SeekAsync(Ms(100)).WaitAsync(Wait));
        var first = (await TakeAsync(pump, Audio, 1))[0];
        Assert.Equal((Ms(-10), Ms(32), (TimeSpan?)null), (first.Timestamp, first.Duration, first.StreamTimestamp));
    }

    [Fact]
    public async Task A_positive_offset_after_a_seek_drops_nothing_after_the_start()
    {
        var packets = Av(10_000);
        var reader = new TimelineReader(packets, Video);
        using var pump = Pump(reader, [VideoLane(100), Pcm()]);
        pump.Start();
        pump.SetAudioOffset(Plus200);

        var start = await pump.SeekAsync(Ms(4100)).WaitAsync(Wait);

        Assert.Equal(Ms(4000), start);
        var audio = await TakeAsync(pump, Audio, 20);
        Assert.Equal((Ms(4200), Ms(4000)), (audio[0].Timestamp, audio[0].StreamTimestamp!.Value)); // the first packet read after the landing
        Assert.True(audio[0].Timestamp >= start);
        Assert.Equal(AudioTimes(packets, 4000).Take(20), audio.Select(s => s.StreamTimestamp!.Value));
        Assert.All(audio, s => AssertShifted(s, Plus200));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task At_open_a_negative_offset_cuts_at_the_start_position(bool pcm)
    {
        var cut = TimeSpan.FromSeconds(1);
        var packets = Av(10_000);
        var reader = new TimelineReader(packets, Video);
        using var pump = Pump(reader, [VideoLane(100), pcm ? Pcm() : Compressed()], audioOffset: Minus150, openAudioCut: cut);
        pump.Start();

        var audio = await TakeAsync(pump, Audio, 20);

        // 1088 (938 to 970) ends before the cut: dropped. 1120 (970 to 1002) straddles it.
        var first = audio[0];
        if (pcm)
        {
            Assert.Equal((cut, Ms(1150), Ms(2)), (first.Timestamp, first.StreamTimestamp!.Value, first.Duration)); // trimmed to the cut
            Assert.Equal(Minus150, first.Timestamp - first.StreamTimestamp.Value); // F1
            Assert.Equal(AudioTimes(packets, 1152).Take(19), audio.Skip(1).Select(s => s.StreamTimestamp!.Value));
        }
        else
        {
            // Compressed below the cut at open is dropped, not kept whole: the frame at 1120 goes too.
            Assert.Equal((Ms(1002), Ms(1152)), (first.Timestamp, first.StreamTimestamp!.Value));
            Assert.Equal(AudioTimes(packets, 1152).Take(20), audio.Select(s => s.StreamTimestamp!.Value));
        }
        Assert.All(audio, s => Assert.True(s.Timestamp >= cut, $"audio served at {s.Timestamp}, before the cut"));
        Assert.All(audio, s => Assert.Equal(Minus150, s.Timestamp - s.StreamTimestamp!.Value));
        AssertUntouched(await TakeAsync(pump, Video, 30), packets, 0); // video is never cut
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_end_drain_is_shifted(bool seekable)
    {
        var packets = Av(2000); // audio to 1984 + 32 ms
        var reader = new TimelineReader(packets, Video);
        var calls = new ConcurrentQueue<string>();
        var held = Ms(2016);
        using var pump = Pump(reader, [VideoLane(100), DrainingAudio(held, calls)], audioOffset: Plus200, seekable: seekable);
        pump.Start();

        var audio = await TakeToEndAsync(pump, Audio);

        Assert.Single(calls, c => c.StartsWith("drain", StringComparison.Ordinal));
        Assert.Equal([.. AudioTimes(packets, 0), held], audio.Select(s => s.StreamTimestamp!.Value));
        Assert.All(audio, s => Assert.Equal(s.StreamTimestamp!.Value + Plus200, s.Timestamp));
        Assert.Equal(held + Plus200, audio[^1].Timestamp);
        for (int i = 1; i < audio.Count; i++)
            Assert.True(audio[i].Timestamp >= audio[i - 1].Timestamp, $"audio went back from {audio[i - 1].Timestamp} to {audio[i].Timestamp}");
    }

    [Fact]
    public async Task Snapshot_audio_ahead_is_in_packet_time()
    {
        var packets = Av(10_000);
        // Everything up to audio at 992 ms is read; the read of the video at 1 s blocks for good.
        var reader = new TimelineReader(packets, Video)
        {
            BlockAt = packets.FindIndex(p => p.StreamIndex == Video && p.Timestamp == Ms(1000)),
        };
        using var pump = Pump(reader, [VideoLane(100), Compressed()], audioOffset: TimeSpan.FromSeconds(-2));
        pump.Start();
        Guard.WaitUntil(() => reader.Blocked, "the reader blocking at 1 s");

        var video = (await pump.ReadAsync(Video).WaitAsync(Wait))!;
        var audio = (await pump.ReadAsync(Audio).WaitAsync(Wait))!;
        Assert.Equal((TimeSpan.FromSeconds(-2), TimeSpan.Zero), (audio.Timestamp, audio.StreamTimestamp!.Value));

        var snapshot = pump.Snapshot();
        Assert.Equal(Ms(992) - audio.StreamTimestamp.Value, snapshot.AudioAhead); // the newest packet minus what was served, both in packet time
        Assert.Equal(Ms(960) - video.Timestamp, snapshot.VideoAhead);
        reader.Release();
    }

    [Fact]
    public async Task An_audio_only_pump_never_shifts()
    {
        var logs = new ConcurrentQueue<string>();
        var packets = Av(10_000, withVideo: false);
        var reader = new TimelineReader(packets, videoStream: null);
        using var pump = Pump(reader, [Compressed()], audioOffset: TimeSpan.FromMilliseconds(500), openAudioCut: TimeSpan.Zero,
            log: logs.Enqueue);
        Assert.Equal(TimeSpan.Zero, pump.AudioOffsetInEffect);
        pump.Start();
        var opening = await TakeAsync(pump, Audio, 10);
        Assert.Equal(AudioTimes(packets, 0).Take(10), opening.Select(s => s.Timestamp));

        pump.SetAudioOffset(Minus150);
        var start = await pump.SeekAsync(Ms(4100)).WaitAsync(Wait);

        Assert.Equal(Ms(4096), start); // the first audio sample that doesn't end by the target
        var audio = await TakeAsync(pump, Audio, 20);
        Assert.Equal(AudioTimes(packets, 4096).Take(20), audio.Select(s => s.Timestamp));
        Assert.All(opening.Concat(audio), s => Assert.Null(s.StreamTimestamp));
        Assert.Equal(TimeSpan.Zero, pump.AudioOffsetInEffect);
        Assert.Equal(TimeSpan.Zero, pump.AudioOffsetWanted);
        Assert.Single(logs, l => l == "audio offset ignored: no video lane");
    }

    [Fact]
    public void TrimPcm_moves_the_stream_time_with_the_time()
    {
        // F1: a trimmed shifted sample keeps Timestamp - StreamTimestamp; an unshifted one keeps no stream time.
        var shifted = new PumpSample(new byte[AudioBytes], Ms(3978), null, Ms(32), true) { StreamTimestamp = Ms(4128) };
        var trimmed = MarqueeSource.TrimPcm(shifted, Ms(4000), 1, 48_000)!;
        Assert.Equal((Ms(4000), Ms(4150), Ms(10)), (trimmed.Timestamp, trimmed.StreamTimestamp, trimmed.Duration));

        var plain = new PumpSample(new byte[AudioBytes], Ms(3978), null, Ms(32), true);
        Assert.Null(MarqueeSource.TrimPcm(plain, Ms(4000), 1, 48_000)!.StreamTimestamp);
    }

    [Fact]
    public void Shift_moves_both_times_and_keeps_the_stream_time()
    {
        var sample = new PumpSample(new byte[4], Ms(1000), Ms(990), Ms(32), true) { Generation = 3, StreamIndex = Audio };

        var shifted = PacketPump.Shift(sample, Minus150);

        Assert.Equal((Ms(850), Ms(840), Ms(1000)), (shifted.Timestamp, shifted.DecodeTimestamp, shifted.StreamTimestamp));
        Assert.Equal((Ms(32), 3, Audio), (shifted.Duration, shifted.Generation, shifted.StreamIndex));
    }
}
