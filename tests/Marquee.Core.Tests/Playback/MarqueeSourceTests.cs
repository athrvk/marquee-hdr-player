using System.Collections.Concurrent;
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
    private static readonly TimeSpan EndTimeout = TimeSpan.FromSeconds(20);

    private sealed record PlayResult(
        bool Opened, bool Ended, string? Failure, TimeSpan EndPosition, TimeSpan Elapsed,
        int VideoSamples, int AudioSamples, IReadOnlyList<string> Logs)
    {
        public override string ToString() =>
            $"opened={Opened} ended={Ended} failure={Failure ?? "none"} position={EndPosition} elapsed={Elapsed} " +
            $"video samples={VideoSamples} audio samples={AudioSamples} log=[{string.Join(" | ", Logs)}]";
    }

    /// <summary>Plays the source muted in a headless MediaPlayer until it ends, fails, or the timeout passes.</summary>
    private static async Task<PlayResult> PlayAsync(MarqueeSource source, TimeSpan timeout)
    {
        var logs = new ConcurrentQueue<string>();
        source.Log += logs.Enqueue;

        var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended = new TaskCompletionSource<TimeSpan>(TaskCreationOptions.RunContinuationsAsynchronously);
        var failed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        var player = new MediaPlayer { IsMuted = true, AutoPlay = false };
        try
        {
            player.MediaOpened += (_, _) => opened.TrySetResult();
            player.MediaEnded += (p, _) => ended.TrySetResult(p.PlaybackSession.Position);
            player.MediaFailed += (_, e) =>
                failed.TrySetResult($"{e.Error} 0x{e.ExtendedErrorCode?.HResult ?? 0:X8} {e.ErrorMessage}");

            player.Source = MediaSource.CreateFromMediaStreamSource(source.Mss);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            player.Play();

            await Task.WhenAny(ended.Task, failed.Task, Task.Delay(timeout));
            return new PlayResult(
                opened.Task.IsCompleted,
                ended.Task.IsCompleted,
                failed.Task.IsCompleted ? failed.Task.Result : null,
                ended.Task.IsCompleted ? ended.Task.Result : TimeSpan.Zero,
                watch.Elapsed,
                source.VideoSamplesServed,
                source.AudioSamplesServed,
                logs.ToArray());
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
    /// The 8 s clip played to its end in real time, with every selected stream consumed: Media Foundation drops a
    /// stream it can't decode without failing, and the rest then runs unpaced, so "MediaEnded fired" alone proves little.
    /// </summary>
    private static void AssertPlayedToEnd(MarqueeSource source, PlayResult result)
    {
        Assert.True(result.Failure is null, $"MediaFailed: {result}");
        Assert.True(result.Opened, $"MediaOpened never fired: {result}");
        Assert.True(result.Ended, $"MediaEnded did not fire within {EndTimeout.TotalSeconds} s: {result}");
        Assert.True(result.Elapsed >= TimeSpan.FromSeconds(6), $"playback was not paced in real time: {result}");
        Assert.True(result.EndPosition >= TimeSpan.FromSeconds(7.5), $"ended early: {result}");
        if (source.Video is not null)
            Assert.True(result.VideoSamples >= 180, $"video was not consumed (192 frames): {result}");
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
        Assert.False(source.Mss.CanSeek);
        Assert.Equal(TimeSpan.FromSeconds(1), source.Mss.BufferTime);

        AssertPlayedToEnd(source, await PlayAsync(source, EndTimeout));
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
    public void Unsupported_video_codec_throws_before_playing()
    {
        var path = SyntheticClips.Vp9Mkv();
        var source = new TrackingSource(new FileByteSource(path));

        Assert.Throws<UnsupportedMediaException>(() => MarqueeSource.Open(source, new PlaybackEnvironment(false, false)));
        Assert.True(source.Disposed, "Open must dispose the source it was given when it throws");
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

    /// <summary>Passes reads through and records disposal.</summary>
    private sealed class TrackingSource(IByteSource inner) : IByteSource
    {
        public bool Disposed { get; private set; }
        public long Length => inner.Length;
        public bool CanSeek => inner.CanSeek;
        public long Position => inner.Position;
        public int Read(Span<byte> buffer) => inner.Read(buffer);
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

        public int Read(Span<byte> buffer)
        {
            if (inner.Position >= failAt) throw new SourceFailedException("injected failure");
            return inner.Read(buffer[..(int)Math.Min(buffer.Length, failAt - inner.Position)]);
        }
    }
}
