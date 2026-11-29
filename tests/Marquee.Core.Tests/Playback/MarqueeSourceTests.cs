using System.Collections.Concurrent;
using Marquee.Core.Audio;
using Marquee.Core.Demux;
using Marquee.Core.IO;
using Marquee.Core.Playback;
using Marquee.Core.Tests.Fixtures;
using Marquee.Core.Video;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace Marquee.Core.Tests.Playback;

public class MarqueeSourceTests
{
    internal static readonly TimeSpan EndTimeout = TimeSpan.FromSeconds(20);

    internal sealed record PlayResult(
        bool Opened, bool Ended, string? Failure, TimeSpan EndPosition, TimeSpan Elapsed,
        int VideoSamples, int AudioSamples, int VideoFrames, IReadOnlyList<string> Logs,
        TimeSpan? FirstPlayingPosition = null, TimeSpan? PausedPosition = null, TimeSpan? ResumedPosition = null)
    {
        public override string ToString() =>
            $"opened={Opened} ended={Ended} failure={Failure ?? "none"} position={EndPosition} elapsed={Elapsed} " +
            $"video samples={VideoSamples} audio samples={AudioSamples} frames presented={VideoFrames} " +
            $"first playing position={FirstPlayingPosition} paused at={PausedPosition} resumed at={ResumedPosition} " +
            $"log=[{string.Join(" | ", Logs)}]";
    }

    /// <summary>
    /// Plays the source muted in a headless MediaPlayer until it ends, fails, or the timeout passes. With video, the
    /// player runs in frame-server mode and counts presented frames: Media Foundation pulls and silently discards
    /// samples it cannot decode, so served samples alone don't prove the video plays.
    /// With <paramref name="pauseAfter"/>, playback is paused that long after it starts, for 1 s, then resumed.
    /// </summary>
    internal static async Task<PlayResult> PlayAsync(MarqueeSource source, TimeSpan timeout, TimeSpan? pauseAfter = null)
    {
        var logs = new ConcurrentQueue<string>();
        source.Log += logs.Enqueue;

        var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var playing = new TaskCompletionSource<TimeSpan>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended = new TaskCompletionSource<TimeSpan>(TaskCreationOptions.RunContinuationsAsynchronously);
        var failed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        var player = new MediaPlayer { IsMuted = true, AutoPlay = false, IsVideoFrameServerEnabled = source.Video is not null };
        int frames = 0;
        try
        {
            player.VideoFrameAvailable += (_, _) => Interlocked.Increment(ref frames);
            player.MediaOpened += (_, _) => opened.TrySetResult();
            player.MediaEnded += (p, _) => ended.TrySetResult(p.PlaybackSession.Position);
            player.MediaFailed += (_, e) =>
                failed.TrySetResult($"{e.Error} 0x{e.ExtendedErrorCode?.HResult ?? 0:X8} {e.ErrorMessage}");
            player.PlaybackSession.PlaybackStateChanged += (s, _) =>
            {
                if (s.PlaybackState == MediaPlaybackState.Playing) playing.TrySetResult(s.Position);
            };

            player.Source = MediaSource.CreateFromMediaStreamSource(source.Mss);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            player.Play();

            TimeSpan? pausedAt = null, resumedAt = null;
            if (pauseAfter is { } pause && await Task.WhenAny(playing.Task, failed.Task, Task.Delay(timeout)) == playing.Task)
            {
                await Task.Delay(pause);
                player.Pause();
                await Task.Delay(TimeSpan.FromSeconds(1));
                pausedAt = player.PlaybackSession.Position;
                player.Play();
                await Task.Delay(TimeSpan.FromMilliseconds(500));
                resumedAt = player.PlaybackSession.Position;
            }

            await Task.WhenAny(ended.Task, failed.Task, Task.Delay(timeout));
            return new PlayResult(
                opened.Task.IsCompleted,
                ended.Task.IsCompleted,
                failed.Task.IsCompleted ? failed.Task.Result : null,
                ended.Task.IsCompleted ? ended.Task.Result : TimeSpan.Zero,
                watch.Elapsed,
                source.VideoSamplesServed,
                source.AudioSamplesServed,
                Volatile.Read(ref frames),
                logs.ToArray(),
                playing.Task.IsCompleted ? playing.Task.Result : null,
                pausedAt,
                resumedAt);
        }
        finally
        {
            player.Pause();
            player.Source = null;
            player.Dispose();
        }
    }

    private static async Task PlayFileToEndAsync(string path, PlaybackEnvironment? env = null)
    {
        env ??= await PlaybackEnvironment.DetectAsync();
        using var source = MarqueeSource.Open(new FileByteSource(path), env);
        AssertPlayedToEnd(source, await PlayAsync(source, EndTimeout));
    }

    /// <summary>
    /// The clip (8 s unless <paramref name="length"/> says otherwise, at 24 fps) played to its end in real time, with
    /// every selected stream consumed: Media Foundation drops a stream it can't decode without failing, and the rest
    /// then runs unpaced, so "MediaEnded fired" alone proves little.
    /// </summary>
    internal static void AssertPlayedToEnd(MarqueeSource source, PlayResult result, TimeSpan? length = null)
    {
        var clip = length ?? TimeSpan.FromSeconds(8);
        int frames = (int)(clip.TotalSeconds * 24);
        Assert.True(result.Failure is null, $"MediaFailed: {result}");
        Assert.True(result.Opened, $"MediaOpened never fired: {result}");
        Assert.True(result.Ended, $"MediaEnded did not fire in time: {result}");
        Assert.True(result.Elapsed >= clip * 0.75, $"playback was not paced in real time: {result}");
        Assert.True(result.EndPosition >= clip - TimeSpan.FromSeconds(0.5), $"ended early: {result}");
        if (source.Video is not null)
        {
            Assert.True(result.VideoSamples >= frames - 12, $"video was not consumed ({frames} frames): {result}");
            // Frame-server events follow the display refresh, not the 24 fps content; a native source gives ~480 here.
            Assert.True(result.VideoFrames >= 100, $"video was not decoded and presented: {result}");
        }
        else
            Assert.Equal(0, result.VideoSamples);
        if (source.Audio is not null)
            Assert.True(result.AudioSamples >= 2, $"audio was not consumed: {result}");
    }

    [FfmpegFact]
    public async Task Plays_hevc_eac3_mkv_to_end()
    {
        var env = await PlaybackEnvironment.DetectAsync();
        using var source = MarqueeSource.Open(new FileByteSource(SyntheticClips.HevcEac3Mkv()), env);

        Assert.Equal("hevc", source.Video?.CodecName);
        Assert.Equal("eac3", source.Audio?.CodecName);
        Assert.Equal(1, source.Audio?.Index); // the default audio track
        Assert.True(source.Mss.CanSeek); // a file, with a known duration
        Assert.Equal(TimeSpan.FromSeconds(1), source.Mss.BufferTime);

        AssertPlayedToEnd(source, await PlayAsync(source, EndTimeout));
    }

    [FfmpegFact]
    public async Task Plays_hevc_bframes_mkv_to_end()
    {
        await PlayFileToEndAsync(SyntheticClips.HevcBframesMkv());
    }

    [FfmpegFact]
    public async Task Plays_h264_bframes_mp4_to_end()
    {
        var env = await PlaybackEnvironment.DetectAsync();
        using var source = MarqueeSource.Open(new FileByteSource(SyntheticClips.H264BframesMp4()), env);

        // The first DTS is negative (edit list) but the first presented frame is at 0: playback starts at 0.
        Assert.Equal(TimeSpan.Zero, source.StartPosition);
        AssertPlayedToEnd(source, await PlayAsync(source, EndTimeout));
    }

    [FfmpegFact]
    public async Task Decode_timestamps_are_monotonic_per_stream()
    {
        var env = await PlaybackEnvironment.DetectAsync();
        foreach (var path in new[] { SyntheticClips.HevcBframesMkv(), SyntheticClips.H264BframesMp4() })
        {
            using var source = MarqueeSource.Open(new FileByteSource(path), env);
            var served = new ConcurrentQueue<(int Stream, TimeSpan Pts, TimeSpan? Dts)>();
            source.SampleServed = s => served.Enqueue((s.Stream, s.Timestamp, s.DecodeTimestamp));

            AssertPlayedToEnd(source, await PlayAsync(source, EndTimeout));

            var video = served.Where(s => s.Stream == source.Video!.Index).ToArray();
            Assert.True(video.Length >= 100, $"{Path.GetFileName(path)}: only {video.Length} video samples");
            foreach (var group in served.GroupBy(s => s.Stream))
            {
                // Never mixed: either every sample has a decode time (non-decreasing) or none does (Media Foundation
                // then reorders by presentation time).
                int withDts = group.Count(s => s.Dts is not null);
                Assert.True(withDts == 0 || withDts == group.Count(),
                    $"{Path.GetFileName(path)} stream {group.Key}: {withDts} of {group.Count()} samples have a decode time");
                TimeSpan? last = null;
                foreach (var s in group)
                {
                    if (s.Dts is not { } dts) continue;
                    Assert.True(last is null || dts >= last,
                        $"{Path.GetFileName(path)} stream {group.Key}: decode time {dts} after {last} (pts {s.Pts})");
                    last = dts;
                }
            }
            // The B-frame stream really is reordered: presentation times are not monotonic in decode order.
            Assert.Contains(video.Zip(video.Skip(1)), pair => pair.Second.Pts < pair.First.Pts);
        }
    }

    [FfmpegFact]
    public async Task Plays_mp4_to_end()
    {
        await PlayFileToEndAsync(SyntheticClips.H264AacMp4());
    }

    [FfmpegFact]
    public async Task Plays_audio_only_mkv()
    {
        var env = await PlaybackEnvironment.DetectAsync();
        using var source = MarqueeSource.Open(new FileByteSource(SyntheticClips.Eac3OnlyMkv()), env);

        Assert.Null(source.Video);
        Assert.Equal("eac3", source.Audio?.CodecName);

        AssertPlayedToEnd(source, await PlayAsync(source, EndTimeout));
    }

    [FfmpegFact]
    public async Task Plays_video_only_mkv()
    {
        var env = await PlaybackEnvironment.DetectAsync();
        using var source = MarqueeSource.Open(new FileByteSource(SyntheticClips.HevcOnlyMkv()), env);

        Assert.Null(source.Audio);
        Assert.Equal("hevc", source.Video?.CodecName);

        AssertPlayedToEnd(source, await PlayAsync(source, EndTimeout));
    }

    [FfmpegFact]
    public void Unsupported_video_codec_throws_before_playing()
    {
        var path = SyntheticClips.Vp9Mkv();
        var source = new TrackingSource(new FileByteSource(path));

        Assert.Throws<UnsupportedMediaException>(() => MarqueeSource.Open(source, new PlaybackEnvironment(false, false)));
        Assert.True(source.Disposed, "Open must dispose the source it was given when it throws");
    }

    [FfmpegFact]
    public async Task Undecodable_audio_is_dropped_and_the_video_plays()
    {
        // E-AC-3 without the Dolby MFT goes to FFmpeg; a decoder factory that fails stands in for a codec FFmpeg lacks.
        using var source = MarqueeSource.Open(
            new FileByteSource(SyntheticClips.HevcEac3Mkv()), new PlaybackEnvironment(false, false),
            _ => throw new NotSupportedException("no decoder in this test"));

        Assert.Equal("hevc", source.Video?.CodecName);
        Assert.Null(source.Audio);

        var result = await PlayAsync(source, EndTimeout);
        AssertPlayedToEnd(source, result);
        Assert.Equal(0, result.AudioSamples);
        // Noted during Open and replayed to the subscriber that PlayAsync attached afterwards.
        Assert.Contains(result.Logs, l => l.Contains("audio stream 1 (eac3) can't be decoded", StringComparison.Ordinal));
    }

    [FfmpegFact]
    public void Undecodable_audio_without_video_is_unsupported()
    {
        var source = new TrackingSource(new FileByteSource(SyntheticClips.Eac3OnlyMkv()));

        Assert.Throws<UnsupportedMediaException>(() => MarqueeSource.Open(
            source, new PlaybackEnvironment(false, false), _ => throw new NotSupportedException("no decoder in this test")));
        Assert.True(source.Disposed);
    }

    [FfmpegFact]
    public void Cover_art_is_not_taken_for_the_video_stream()
    {
        using var source = MarqueeSource.Open(
            new FileByteSource(SyntheticClips.AudioWithCoverMkv()), new PlaybackEnvironment(false, false));

        Assert.Null(source.Video); // the PNG cover is an attached picture, not a video to hand to Windows
        Assert.Equal("eac3", source.Audio?.CodecName);
    }

    [FfmpegFact]
    public async Task Plays_file_with_many_unselected_tracks()
    {
        var env = await PlaybackEnvironment.DetectAsync();
        using var source = MarqueeSource.Open(new FileByteSource(SyntheticClips.ManyTracksMkv()), env);

        Assert.Equal(0, source.Video?.Index);
        Assert.Equal(4, source.Audio?.Index); // the default track, not the first audio track
        Assert.True(source.Audio?.IsDefault);

        AssertPlayedToEnd(source, await PlayAsync(source, EndTimeout));
    }

    [FfmpegFact]
    public async Task Plays_poorly_interleaved_file()
    {
        var env = await PlaybackEnvironment.DetectAsync();
        using var source = MarqueeSource.Open(new FileByteSource(SyntheticClips.PoorlyInterleavedMkv()), env);

        Assert.Equal("pcm_s16le", source.Audio?.CodecName); // decoded to PCM by FFmpeg

        AssertPlayedToEnd(source, await PlayAsync(source, EndTimeout));
    }

    [FfmpegFact]
    public async Task Plays_eac3_decoded_to_pcm_without_the_dolby_decoder()
    {
        // On a machine with the Dolby MFT, DetectAsync routes E-AC-3 compressed; force the FFmpeg PCM path.
        await PlayFileToEndAsync(SyntheticClips.HevcEac3Mkv(), new PlaybackEnvironment(false, false));
    }

    [FfmpegFact]
    public async Task Plays_hevc_dts_mkv_with_the_dts_decoded_to_pcm()
    {
        using var source = MarqueeSource.Open(
            new FileByteSource(SyntheticClips.HevcDtsMkv()), new PlaybackEnvironment(false, false));

        // Not dropped as undecodable: a dropped track would still "play to the end", video only.
        Assert.Equal("dts", source.Audio?.CodecName);
        Assert.Equal("hevc", source.Video?.CodecName);

        AssertPlayedToEnd(source, await PlayAsync(source, EndTimeout));
    }

    [FfmpegFact]
    public async Task Plays_hevc_aac_mpegts_to_end()
    {
        var env = await PlaybackEnvironment.DetectAsync();
        using var source = MarqueeSource.Open(new FileByteSource(SyntheticClips.HevcAacTs()), env);

        Assert.Equal("hevc", source.Video?.CodecName);
        Assert.Equal("aac", source.Audio?.CodecName);
        // TS timestamps start late (about 1.4 s here): the first Starting reports that as the actual start, not 0.
        Assert.InRange(source.StartPosition.TotalSeconds, 1.0, 2.0);

        // Paused 1 s in, then resumed: exercises a second Starting request.
        var result = await PlayAsync(source, EndTimeout, pauseAfter: TimeSpan.FromSeconds(1));
        AssertPlayedToEnd(source, result);
        // With the start reported, positions count from it: about 1 s after 1 s of playback (reporting 0 gave ~2.4 s,
        // the raw timestamp), and the resume (no new start position) carries on from the pause.
        Assert.True(result.PausedPosition is { } paused && paused.TotalSeconds is >= 0.5 and < 1.9, $"position at pause: {result}");
        Assert.True(result.ResumedPosition >= result.PausedPosition, $"resume went back: {result}");
    }

    [FfmpegFact]
    public void Start_position_is_zero_for_a_file_that_starts_at_zero()
    {
        using var source = MarqueeSource.Open(
            new FileByteSource(SyntheticClips.HevcEac3Mkv()), new PlaybackEnvironment(false, false));

        Assert.Equal(TimeSpan.Zero, source.StartPosition);
    }

    [FfmpegFact]
    public async Task Plays_file_whose_audio_ends_30s_before_video()
    {
        var path = SyntheticClips.ShortAudioMkv();
        var length = TimeSpan.FromSeconds(45);
        // The hang needs the overflow budget spent before the demuxer reaches the end, as 64 MB is by a large file's
        // video. This small clip gets about 12 s of its own bitrate: enough to get 10 s past the audio's end first,
        // well short of the 30 s of video that follow it.
        long budget = new FileInfo(path).Length * 12 / 45;
        var env = await PlaybackEnvironment.DetectAsync();
        using var source = MarqueeSource.Open(new FileByteSource(path), env, audio => new PcmDecoder(audio), budget);

        var result = await PlayAsync(source, length + TimeSpan.FromSeconds(25));

        AssertPlayedToEnd(source, result, length);
        Assert.True(source.LastAudioTimestampServed >= TimeSpan.FromSeconds(14),
            $"audio was not played to its own end at 15 s (last {source.LastAudioTimestampServed}): {result}");
        Assert.Contains(result.Logs, l => l.Contains($"stream {source.Audio!.Index} ended", StringComparison.Ordinal));
    }

    [FfmpegFact]
    public async Task Lagging_audio_is_not_ended_early()
    {
        // Audio muxed 12 s behind the video is always more than 10 s stale, but with the real budget it never causes
        // pressure, so it must be served to the end.
        var length = TimeSpan.FromSeconds(30);
        var env = await PlaybackEnvironment.DetectAsync();
        using var source = MarqueeSource.Open(new FileByteSource(SyntheticClips.LaggingAudioMkv()), env);

        var result = await PlayAsync(source, length + TimeSpan.FromSeconds(25));

        AssertPlayedToEnd(source, result, length);
        Assert.True(source.LastAudioTimestampServed - source.StartPosition >= length - TimeSpan.FromSeconds(1),
            $"audio stopped early (last {source.LastAudioTimestampServed}): {result}");
        Assert.DoesNotContain(result.Logs, l => l.Contains(" ended", StringComparison.Ordinal));
    }

    [FfmpegFact]
    public async Task Source_failure_mid_playback_ends_cleanly_with_a_log()
    {
        var path = SyntheticClips.HevcEac3Mkv();
        var failAt = new FileInfo(path).Length / 2;
        using var source = MarqueeSource.Open(
            new FailingSource(new FileByteSource(path), failAt), new PlaybackEnvironment(false, false));

        var result = await PlayAsync(source, EndTimeout);

        Assert.True(result.Failure is null, $"MediaFailed: {result}");
        Assert.True(result.Ended, $"playback did not end after the source failed: {result}");
        Assert.Contains(result.Logs, l => l.Contains("injected failure", StringComparison.Ordinal));
    }

    [FfmpegFact]
    public void Dispose_stops_a_blocked_pump_promptly()
    {
        // Nobody consumes, so the pump fills its queues and blocks; Dispose must still return quickly.
        var source = new TrackingSource(new FileByteSource(SyntheticClips.HevcEac3Mkv()));
        var marquee = MarqueeSource.Open(source, new PlaybackEnvironment(false, false));
        Thread.Sleep(500);

        var watch = System.Diagnostics.Stopwatch.StartNew();
        marquee.Dispose();
        watch.Stop();

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"Dispose took {watch.Elapsed}");
        Assert.True(marquee.PumpExited.Wait(TimeSpan.FromSeconds(5)), "pump thread did not exit");
        Assert.True(source.Disposed);
        marquee.Dispose(); // idempotent
    }

    [Fact]
    public void Dts_policy_seeds_from_the_first_dts_holds_backward_ones_and_restarts_after_a_seek()
    {
        var logs = new List<string>();
        var dts = new MarqueeSource.DtsPolicy(logs.Add);
        static TimeSpan Ms(int ms) => TimeSpan.FromMilliseconds(ms);

        Assert.Equal(Ms(-80), dts.Resolve(Ms(-80), Ms(0)));  // a negative first DTS is kept, not clamped to 0
        Assert.Equal(Ms(-40), dts.Resolve(Ms(-40), Ms(120)));
        Assert.Equal(Ms(-40), dts.Resolve(Ms(-60), Ms(40)));  // backwards: held
        Assert.Equal(Ms(-40), dts.Resolve(Ms(-50), Ms(40)));
        Assert.Single(logs, l => l.Contains("backwards", StringComparison.Ordinal)); // logged once
        Assert.Equal(Ms(-40), dts.Resolve(null, Ms(80)));     // missing: repeated

        dts.Reset(); // a seek: the next DTS is taken as it is, even though it is far below the last one
        Assert.Equal(Ms(10_000), dts.Resolve(Ms(10_000), Ms(10_080)));
        dts.Reset();
        Assert.Equal(Ms(20_080), dts.Resolve(null, Ms(20_080))); // nothing to repeat yet: the presentation time
        Assert.Equal(Ms(20_080), dts.Resolve(Ms(20_000), Ms(20_120)));

        var none = new MarqueeSource.DtsPolicy(logs.Add);
        Assert.Null(none.Resolve(null, Ms(0)));
        none.Reset(); // whether the stream has decode times does not change with a seek
        Assert.Null(none.Resolve(Ms(40), Ms(40)));
    }

    [Fact]
    public void Pcm_trim_drops_the_frames_before_the_start()
    {
        // 1024 stereo float frames at 48 kHz from 1.0 s; trimmed to 1.01 s: 480 frames go.
        var data = new byte[1024 * 2 * sizeof(float)];
        for (int i = 0; i < data.Length; i++) data[i] = (byte)(i / 8);
        var sample = new PumpSample(data, TimeSpan.FromSeconds(1), null, TimeSpan.FromTicks(1024 * TimeSpan.TicksPerSecond / 48000), true);

        var trimmed = MarqueeSource.TrimPcm(sample, TimeSpan.FromSeconds(1.01), channels: 2, sampleRate: 48000)!;

        Assert.Equal(544 * 8, trimmed.Data.Length);
        Assert.Equal(data[480 * 8], trimmed.Data[0]);
        Assert.Equal(TimeSpan.FromSeconds(1.01), trimmed.Timestamp);
        Assert.Equal(TimeSpan.FromTicks(544 * TimeSpan.TicksPerSecond / 48000), trimmed.Duration);
        Assert.Same(sample, MarqueeSource.TrimPcm(sample, TimeSpan.FromSeconds(0.5), 2, 48000)); // nothing before
        Assert.Null(MarqueeSource.TrimPcm(sample, TimeSpan.FromSeconds(2), 2, 48000));           // nothing left
    }

    /// <summary>Passes reads through and records disposal.</summary>
    private sealed class TrackingSource(IByteSource inner) : IByteSource
    {
        public bool Disposed { get; private set; }
        public long Length => inner.Length;
        public bool CanSeek => inner.CanSeek;
        public long Position => inner.Position;
        public int Read(Span<byte> buffer) => inner.Read(buffer);
        public void InterruptRead() => inner.InterruptRead();
        public void ClearInterrupt() => inner.ClearInterrupt();
        public long Seek(long offset) => inner.Seek(offset);

        public void Dispose()
        {
            Disposed = true;
            inner.Dispose();
        }
    }

    /// <summary>Fails permanently, as a resilient source does when it gives up, once a read reaches an offset.</summary>
    private sealed class FailingSource(IByteSource inner, long failAt) : IByteSource
    {
        public long Length => inner.Length;
        public bool CanSeek => inner.CanSeek;
        public long Position => inner.Position;
        public long Seek(long offset) => inner.Seek(offset);
        public void Dispose() => inner.Dispose();
        public void InterruptRead() => inner.InterruptRead();
        public void ClearInterrupt() => inner.ClearInterrupt();

        public int Read(Span<byte> buffer)
        {
            if (inner.Position >= failAt) throw new SourceFailedException("injected failure");
            return inner.Read(buffer[..(int)Math.Min(buffer.Length, failAt - inner.Position)]);
        }
    }
}
