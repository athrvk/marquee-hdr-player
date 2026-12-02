using System.Collections.Concurrent;
using Marquee.Core.Audio;
using Marquee.Core.Demux;
using Marquee.Core.IO;
using Marquee.Core.Playback;
using Marquee.Core.Tests.Fixtures;
using Marquee.Core.Tests.IO;
using Marquee.Core.Video;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace Marquee.Core.Tests.Playback;

public class MarqueeSourceTests
{
    /// <summary>The length of most synthetic clips.</summary>
    internal static readonly TimeSpan ClipLength = TimeSpan.FromSeconds(8);

    internal sealed record PlayResult(
        bool Opened, bool Ended, string? Failure, TimeSpan EndPosition, TimeSpan Elapsed,
        int VideoSamples, int AudioSamples, int VideoFrames, IReadOnlyList<string> Logs,
        TimeSpan? PausedPosition = null, TimeSpan? PausedServedEnd = null, TimeSpan? ResumedPosition = null,
        TimeSpan? AudioServedEnd = null, int? FramesAtLastVideoServed = null, int? FramesAtEnd = null,
        TimeSpan ServedEnd = default)
    {
        // Elapsed is diagnostics only: real-time pacing is an owner acceptance check, never asserted here.
        public override string ToString() =>
            $"opened={Opened} ended={Ended} failure={Failure ?? "none"} position={EndPosition} served to={ServedEnd} elapsed={Elapsed} " +
            $"video samples={VideoSamples} audio samples={AudioSamples} frames presented={VideoFrames} " +
            $"paused at={PausedPosition} (served to {PausedServedEnd}) resumed at={ResumedPosition} audio served to={AudioServedEnd} " +
            $"frames at the last video sample served={FramesAtLastVideoServed} at the end={FramesAtEnd} " +
            $"log=[{string.Join(" | ", Logs)}]";
    }

    /// <summary>
    /// Plays the source muted in a headless MediaPlayer until it ends or fails. With video, the player runs in
    /// frame-server mode and counts presented frames: Media Foundation pulls and silently discards samples it cannot
    /// decode, so served samples alone don't prove the video plays.
    /// <list type="bullet">
    /// <item>The wait for the end is only a hang guard: the media's <paramref name="length"/> (8 s by default) plus
    /// <see cref="Guard.HangGuard"/>, plus however long <paramref name="whilePlaying"/> takes.</item>
    /// <item>With <paramref name="pauseAt"/>, playback is paused once the position reaches it, then resumed once the
    /// player reports Paused, and the result has the positions at the pause and once it moves on again.</item>
    /// <item><paramref name="whilePlaying"/> runs right after playback starts (and the pause, if any); the end is awaited
    /// after it.</item>
    /// <item>With <paramref name="start"/>, the player plays a <see cref="MediaPlaybackItem"/> whose position is set to that
    /// start once it has opened, before Play (as Retry does).</item>
    /// </list>
    /// </summary>
    internal static async Task<PlayResult> PlayAsync(
        MarqueeSource source, TimeSpan? length = null, TimeSpan? pauseAt = null, Func<MediaPlaybackSession, Task>? whilePlaying = null,
        TimeSpan? start = null)
    {
        var logs = new ConcurrentQueue<string>();
        source.Log += logs.Enqueue;
        long servedEndTicks = 0, audioEndTicks = -1;
        int frames = 0, framesAtLastVideo = -1, framesAtEnd = -1;
        var priorServed = source.SampleServed;
        source.SampleServed = s =>
        {
            priorServed?.Invoke(s);
            if (s.Stream == source.Video?.Index) Volatile.Write(ref framesAtLastVideo, Volatile.Read(ref frames));
            long end = (s.Timestamp + s.Duration - source.StartPosition).Ticks;
            Raise(ref servedEndTicks, end);
            if (s.Stream == source.Audio?.Index) Raise(ref audioEndTicks, end);
        };

        static void Raise(ref long max, long value)
        {
            long seen;
            while (value > (seen = Interlocked.Read(ref max)) && Interlocked.CompareExchange(ref max, value, seen) != seen) { }
        }

        var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended = new TaskCompletionSource<TimeSpan>(TaskCreationOptions.RunContinuationsAsynchronously);
        var failed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        var player = new MediaPlayer { IsMuted = true, AutoPlay = false, IsVideoFrameServerEnabled = source.Video is not null };
        try
        {
            player.VideoFrameAvailable += (_, _) => Interlocked.Increment(ref frames);
            player.MediaOpened += (_, _) => opened.TrySetResult();
            player.MediaEnded += (p, _) =>
            {
                Volatile.Write(ref framesAtEnd, Volatile.Read(ref frames));
                ended.TrySetResult(p.PlaybackSession.Position);
            };
            player.MediaFailed += (_, e) =>
                failed.TrySetResult($"{e.Error} 0x{e.ExtendedErrorCode?.HResult ?? 0:X8} {e.ErrorMessage}");

            var media = MediaSource.CreateFromMediaStreamSource(source.Mss);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            if (start is { } from)
            {
                // From a start time, as Retry starts its new item: the position is set once the media has opened, then
                // Play. (Not new MediaPlaybackItem(media, start): that trims the item, so its positions count from the start.)
                player.Source = new MediaPlaybackItem(media);
                await Guard.CompletedAsync(Task.WhenAny(opened.Task, failed.Task), "the media opening");
                if (!failed.Task.IsCompleted) player.PlaybackSession.Position = from;
            }
            else
                player.Source = media;
            player.Play();

            TimeSpan? pausedAt = null, pausedServedEnd = null, resumedAt = null;
            if (pauseAt is { } at)
            {
                var session = player.PlaybackSession;
                await Guard.WaitUntilAsync(() => failed.Task.IsCompleted || session.Position >= at, $"playback reaching {at}");
                if (!failed.Task.IsCompleted)
                {
                    player.Pause();
                    await Guard.WaitUntilAsync(
                        () => failed.Task.IsCompleted || session.PlaybackState == MediaPlaybackState.Paused, "the player pausing");
                    pausedAt = session.Position;
                    pausedServedEnd = TimeSpan.FromTicks(Interlocked.Read(ref servedEndTicks));
                    player.Play();
                    var paused = pausedAt.Value;
                    await Guard.WaitUntilAsync(() => failed.Task.IsCompleted || session.Position > paused, "playback moving on after the resume");
                    resumedAt = session.Position;
                }
            }

            if (whilePlaying is not null) await whilePlaying(player.PlaybackSession);

            await Task.WhenAny(ended.Task, failed.Task, Task.Delay((length ?? ClipLength) + Guard.HangGuard));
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
                pausedAt,
                pausedServedEnd,
                resumedAt,
                Interlocked.Read(ref audioEndTicks) is var a and >= 0 ? TimeSpan.FromTicks(a) : null,
                Volatile.Read(ref framesAtLastVideo) is var l and >= 0 ? l : null,
                Volatile.Read(ref framesAtEnd) is var e and >= 0 ? e : null,
                TimeSpan.FromTicks(Interlocked.Read(ref servedEndTicks)));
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
        using var source = GuardedOpen.Open(new FileByteSource(path), env);
        AssertPlayedToEnd(source, await PlayAsync(source));
    }

    /// <summary>
    /// The clip (8 s unless <paramref name="length"/> says otherwise, at 24 fps) played to its end with every selected
    /// stream consumed: Media Foundation drops a stream it can't decode without failing, and the rest then runs unpaced,
    /// so "MediaEnded fired" alone proves little. Every check is on content (positions, samples, frames), never on how
    /// long it took: real-time pacing is an owner acceptance check.
    /// </summary>
    /// <param name="audioLength">Where the audio track ends, when it ends before the clip.</param>
    internal static void AssertPlayedToEnd(
        MarqueeSource source, PlayResult result, TimeSpan? length = null, TimeSpan? audioLength = null)
    {
        var clip = length ?? ClipLength;
        int frames = (int)(clip.TotalSeconds * 24);
        Assert.True(result.Failure is null, $"MediaFailed: {result}");
        Assert.True(result.Opened, $"MediaOpened never fired: {result}");
        Assert.True(result.Ended, $"MediaEnded did not fire: {result}");
        // Both ways. A late end: a timeline that is not 0-based (the streams' raw timestamps) would serve samples past
        // the clip's length, so that is bounded on the served samples (content), not on the player's clock, which at
        // MediaEnded is wall-clock dependent. An early end: the position can only be larger when read late, so the lower
        // bound on the position cannot fail because the machine is slow.
        Assert.True(result.EndPosition >= clip - TimeSpan.FromSeconds(0.5), $"ended early: {result}");
        Assert.True(result.ServedEnd <= clip + TimeSpan.FromSeconds(0.5), $"samples served past the clip's length: {result}");
        if (source.Video is not null)
        {
            Assert.True(result.VideoSamples >= frames - 12, $"video was not consumed ({frames} frames): {result}");
            // Decoded and presented to the end: the player was still presenting frames after the whole video stream had
            // been handed to it (it presents what it holds before MediaEnded). A stream it dropped as undecodable shows
            // none. Anchored in the content, not in how many frames the display refresh produced in real time:
            // presentation cadence is an owner acceptance check.
            Assert.True(result.FramesAtEnd > result.FramesAtLastVideoServed, $"video was not decoded and presented to the end: {result}");
        }
        else
            Assert.Equal(0, result.VideoSamples);
        if (source.Audio is not null)
        {
            Assert.True(result.AudioSamples >= 2, $"audio was not consumed: {result}");
            var audioEnd = audioLength ?? clip;
            // Where the last audio sample served ends (some files carry seconds of PCM per packet).
            Assert.True(result.AudioServedEnd >= audioEnd - TimeSpan.FromSeconds(0.5),
                $"audio was not served to its end at {audioEnd}: {result}");
        }
    }

    [Trait("Category", "Playback")]
    [FfmpegFact]
    public async Task Plays_hevc_eac3_mkv_to_end()
    {
        var env = await PlaybackEnvironment.DetectAsync();
        using var source = GuardedOpen.Open(new FileByteSource(SyntheticClips.HevcEac3Mkv()), env);

        Assert.Equal("hevc", source.Video?.CodecName);
        Assert.Equal("eac3", source.Audio?.CodecName);
        Assert.Equal(1, source.Audio?.Index); // the default audio track
        Assert.True(source.Mss.CanSeek); // a file, with a known duration
        Assert.Equal(TimeSpan.FromSeconds(1), source.Mss.BufferTime);

        AssertPlayedToEnd(source, await PlayAsync(source));
    }

    [Trait("Category", "Playback")]
    [FfmpegFact]
    public async Task Playback_from_a_start_time_begins_at_the_keyframe_at_or_before_it()
    {
        // Retry opens a new item and, once it has opened, sets the position to the start, then plays (PlayAsync's start).
        // Media Foundation may already have prerolled from 0 by then (generation 0); the start is one seek, and the first
        // video sample of its generation is the keyframe at or before the start (keyframes every 2 s). The timeline stays
        // the media's own: playback ends at the clip's end, not 4.3 s short of it as a trimmed item
        // (new MediaPlaybackItem(media, start)) would report, which would break the bar, the skips and seeking back.
        foreach (var env in new[] { new PlaybackEnvironment(false, false), await PlaybackEnvironment.DetectAsync() })
        {
            using var source = GuardedOpen.Open(new FileByteSource(SyntheticClips.HevcEac3Mkv()), env);
            var served = new ConcurrentQueue<MarqueeSource.ServedSample>();
            var reports = new ConcurrentQueue<MarqueeSource.ReportedStart>();
            source.SeekReported = reports.Enqueue;
            source.SampleServed = served.Enqueue;
            var start = TimeSpan.FromSeconds(4.3);

            var result = await PlayAsync(source, start: start);

            Assert.True(result.Failure is null, $"({env}) {result}");
            Assert.True(result.Ended, $"MediaEnded did not fire ({env}): {result}");
            var seek = Assert.Single(reports); // one seek, to the start (a preroll from 0 is no seek)
            Assert.Equal(TimeSpan.FromSeconds(4), seek.Start - source.StartPosition);
            var firstVideo = served.First(s => s.Stream == source.Video!.Index && s.Generation == seek.Generation);
            Assert.True(firstVideo.IsKeyframe, $"the first video sample at {firstVideo.Timestamp} is not a keyframe ({env})");
            Assert.Equal(seek.Start, firstVideo.Timestamp);
            var onTimeline = firstVideo.Timestamp - source.StartPosition;
            Assert.True(onTimeline <= start && onTimeline > start - TimeSpan.FromSeconds(2),
                $"the first video sample at {onTimeline} is not within one GOP at or before {start} ({env})");
            Assert.DoesNotContain(served, s => s.Generation > seek.Generation); // no further seek
            Assert.True(result.EndPosition >= ClipLength - TimeSpan.FromSeconds(0.5), $"ended early ({env}): {result}");
        }
    }

    [Trait("Category", "Playback")]
    [FfmpegFact]
    public async Task Plays_hevc_bframes_mkv_to_end()
    {
        await PlayFileToEndAsync(SyntheticClips.HevcBframesMkv());
    }

    [Trait("Category", "Playback")]
    [FfmpegFact]
    public async Task Plays_h264_bframes_mp4_to_end()
    {
        var env = await PlaybackEnvironment.DetectAsync();
        using var source = GuardedOpen.Open(new FileByteSource(SyntheticClips.H264BframesMp4()), env);

        // The first DTS is negative (edit list) but the first presented frame is at 0: playback starts at 0.
        Assert.Equal(TimeSpan.Zero, source.StartPosition);
        AssertPlayedToEnd(source, await PlayAsync(source));
    }

    [Trait("Category", "Playback")]
    [FfmpegFact]
    public async Task Decode_timestamps_are_monotonic_per_stream()
    {
        var env = await PlaybackEnvironment.DetectAsync();
        foreach (var path in new[] { SyntheticClips.HevcBframesMkv(), SyntheticClips.H264BframesMp4() })
        {
            using var source = GuardedOpen.Open(new FileByteSource(path), env);
            var served = new ConcurrentQueue<(int Stream, TimeSpan Pts, TimeSpan? Dts)>();
            source.SampleServed = s => served.Enqueue((s.Stream, s.Timestamp, s.DecodeTimestamp));

            AssertPlayedToEnd(source, await PlayAsync(source));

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

    [Trait("Category", "Playback")]
    [FfmpegFact]
    public async Task Plays_mp4_to_end()
    {
        await PlayFileToEndAsync(SyntheticClips.H264AacMp4());
    }

    [Trait("Category", "Playback")]
    [FfmpegFact]
    public async Task Plays_audio_only_mkv()
    {
        var env = await PlaybackEnvironment.DetectAsync();
        using var source = GuardedOpen.Open(new FileByteSource(SyntheticClips.Eac3OnlyMkv()), env);

        Assert.Null(source.Video);
        Assert.Equal("eac3", source.Audio?.CodecName);

        AssertPlayedToEnd(source, await PlayAsync(source));
    }

    [Trait("Category", "Playback")]
    [FfmpegFact]
    public async Task Plays_video_only_mkv()
    {
        var env = await PlaybackEnvironment.DetectAsync();
        using var source = GuardedOpen.Open(new FileByteSource(SyntheticClips.HevcOnlyMkv()), env);

        Assert.Null(source.Audio);
        Assert.Equal("hevc", source.Video?.CodecName);

        AssertPlayedToEnd(source, await PlayAsync(source));
    }

    [FfmpegFact]
    public void Unsupported_video_codec_throws_before_playing()
    {
        var path = SyntheticClips.Vp9Mkv();
        var source = new TrackingSource(new FileByteSource(path));

        Assert.Throws<UnsupportedMediaException>(() => GuardedOpen.Open(source, new PlaybackEnvironment(false, false)));
        Assert.True(source.Disposed, "Open must dispose the source it was given when it throws");
    }

    [Trait("Category", "Playback")]
    [FfmpegFact]
    public async Task Undecodable_audio_is_dropped_and_the_video_plays()
    {
        // E-AC-3 without the Dolby MFT goes to FFmpeg; a decoder factory that fails stands in for a codec FFmpeg lacks.
        using var source = GuardedOpen.Open(
            new FileByteSource(SyntheticClips.HevcEac3Mkv()), new PlaybackEnvironment(false, false),
            _ => throw new NotSupportedException("no decoder in this test"));

        Assert.Equal("hevc", source.Video?.CodecName);
        Assert.Null(source.Audio);

        var result = await PlayAsync(source);
        AssertPlayedToEnd(source, result);
        Assert.Equal(0, result.AudioSamples);
        // Noted during Open and replayed to the subscriber that PlayAsync attached afterwards.
        Assert.Contains(result.Logs, l => l.Contains("audio stream 1 (eac3) can't be decoded", StringComparison.Ordinal));
    }

    [FfmpegFact]
    public void Undecodable_audio_without_video_is_unsupported()
    {
        var source = new TrackingSource(new FileByteSource(SyntheticClips.Eac3OnlyMkv()));

        Assert.Throws<UnsupportedMediaException>(() => GuardedOpen.Open(
            source, new PlaybackEnvironment(false, false), _ => throw new NotSupportedException("no decoder in this test")));
        Assert.True(source.Disposed);
    }

    [FfmpegFact]
    public void MarqueeSource_keeps_the_DV_codec_string()
    {
        // The synthetic clip is plain HEVC: no Dolby Vision tag, nothing dropped (the tagged path is VideoFormatBuilder's).
        using var source = GuardedOpen.Open(new FileByteSource(SyntheticClips.HevcEac3Mkv()), new PlaybackEnvironment(true, false));

        Assert.Null(source.DvCodecString);
        Assert.False(source.DvLayersDropped);
    }

    [FfmpegFact]
    public void Subtitle_codecs_come_from_the_demuxer()
    {
        // Video 0, audio 1-4, subtitles 5-8: SRT, SRT, ASS, SRT (see SyntheticClips.MultiLanguage).
        using var source = GuardedOpen.Open(new FileByteSource(SyntheticClips.MultiLanguageMkv()), new PlaybackEnvironment(false, false));

        Assert.Equal("subrip", source.SubtitleCodec(5));
        Assert.Equal("subrip", source.SubtitleCodec(6));
        Assert.Equal("ass", source.SubtitleCodec(7));
        Assert.Equal("subrip", source.SubtitleCodec(8));
        Assert.Null(source.SubtitleCodec(0)); // the video stream
        Assert.Null(source.SubtitleCodec(1000)); // no such stream (a subtitle file's index)
    }

    [FfmpegFact]
    public void The_audio_route_is_readable()
    {
        using (var pcm = GuardedOpen.Open(new FileByteSource(SyntheticClips.HevcEac3Mkv()), new PlaybackEnvironment(false, false)))
        {
            Assert.Equal("eac3", pcm.Audio?.CodecName);
            Assert.False(pcm.SelectedAudioCompressed); // no Dolby decoder: FFmpeg decodes it to PCM
        }

        using var compressed = GuardedOpen.Open(new FileByteSource(SyntheticClips.HevcEac3Mkv()), new PlaybackEnvironment(false, true));
        Assert.Equal("eac3", compressed.Audio?.CodecName);
        Assert.True(compressed.SelectedAudioCompressed);
    }

    [FfmpegFact]
    public void The_audio_route_follows_the_selected_track()
    {
        // Many tracks, no Dolby decoder: stream 1 (AC-3) is decoded to PCM, stream 2 (AAC) goes to Windows compressed.
        var env = new PlaybackEnvironment(false, false);
        using (var ac3 = GuardedOpen.Open(new FileByteSource(SyntheticClips.ManyTracksMkv()), env, preferredAudioStream: 1))
        {
            Assert.Equal("ac3", ac3.Audio?.CodecName);
            Assert.False(ac3.SelectedAudioCompressed);
        }

        using var aac = GuardedOpen.Open(new FileByteSource(SyntheticClips.ManyTracksMkv()), env, preferredAudioStream: 2);
        Assert.Equal("aac", aac.Audio?.CodecName);
        Assert.True(aac.SelectedAudioCompressed);
    }

    [FfmpegFact]
    public async Task Snapshot_of_a_local_file_has_no_read_ahead()
    {
        using var source = GuardedOpen.Open(new FileByteSource(SyntheticClips.HevcEac3Mkv()), new PlaybackEnvironment(false, false));

        var before = source.Snapshot();
        Assert.Null(before.ReadAheadBufferedBytes);
        Assert.Null(before.ReadAheadCapacityBytes);
        Assert.Null(before.VideoAhead); // nothing served yet
        Assert.Equal(0, before.VideoSamplesServed);

        Assert.NotNull(await source.TakeQueuedAsync(source.Video!.Index).WaitAsync(Guard.HangGuard));
        Assert.NotNull(source.Snapshot().VideoAhead);
    }

    [FfmpegFact]
    public void Snapshot_reports_the_read_ahead_of_a_read_ahead_source()
    {
        const long capacity = 4L * 1024 * 1024;
        using var source = GuardedOpen.Open(
            new ReadAheadSource(new FileByteSource(SyntheticClips.HevcEac3Mkv()), capacity), new PlaybackEnvironment(false, false));

        var snapshot = source.Snapshot();
        Assert.Equal(capacity, snapshot.ReadAheadCapacityBytes);
        Assert.InRange(snapshot.ReadAheadBufferedBytes!.Value, 0, capacity);
    }

    [FfmpegFact]
    public void Snapshot_after_dispose_is_empty()
    {
        var source = GuardedOpen.Open(
            new ReadAheadSource(new FileByteSource(SyntheticClips.HevcEac3Mkv()), 1024 * 1024), new PlaybackEnvironment(false, false));
        source.Dispose();

        Assert.Equal(new SourceSnapshot(null, null, null, null, 0), source.Snapshot());
    }

    [FfmpegFact]
    public void Cover_art_is_not_taken_for_the_video_stream()
    {
        using var source = GuardedOpen.Open(
            new FileByteSource(SyntheticClips.AudioWithCoverMkv()), new PlaybackEnvironment(false, false));

        Assert.Null(source.Video); // the PNG cover is an attached picture, not a video to hand to Windows
        Assert.Equal("eac3", source.Audio?.CodecName);
    }

    [Trait("Category", "Playback")]
    [FfmpegFact]
    public async Task Plays_file_with_many_unselected_tracks()
    {
        var env = await PlaybackEnvironment.DetectAsync();
        using var source = GuardedOpen.Open(new FileByteSource(SyntheticClips.ManyTracksMkv()), env);

        Assert.Equal(0, source.Video?.Index);
        Assert.Equal(4, source.Audio?.Index); // the default track, not the first audio track
        Assert.True(source.Audio?.IsDefault);

        AssertPlayedToEnd(source, await PlayAsync(source));
    }

    [Trait("Category", "Playback")]
    [FfmpegFact]
    public async Task Plays_poorly_interleaved_file()
    {
        var env = await PlaybackEnvironment.DetectAsync();
        using var source = GuardedOpen.Open(new FileByteSource(SyntheticClips.PoorlyInterleavedMkv()), env);

        Assert.Equal("pcm_s16le", source.Audio?.CodecName); // decoded to PCM by FFmpeg

        AssertPlayedToEnd(source, await PlayAsync(source));
    }

    [Trait("Category", "Playback")]
    [FfmpegFact]
    public async Task Plays_eac3_decoded_to_pcm_without_the_dolby_decoder()
    {
        // On a machine with the Dolby MFT, DetectAsync routes E-AC-3 compressed; force the FFmpeg PCM path.
        await PlayFileToEndAsync(SyntheticClips.HevcEac3Mkv(), new PlaybackEnvironment(false, false));
    }

    [Trait("Category", "Playback")]
    [FfmpegFact]
    public async Task Plays_hevc_dts_mkv_with_the_dts_decoded_to_pcm()
    {
        using var source = GuardedOpen.Open(
            new FileByteSource(SyntheticClips.HevcDtsMkv()), new PlaybackEnvironment(false, false));

        // Not dropped as undecodable: a dropped track would still "play to the end", video only.
        Assert.Equal("dts", source.Audio?.CodecName);
        Assert.Equal("hevc", source.Video?.CodecName);

        AssertPlayedToEnd(source, await PlayAsync(source));
    }

    [Trait("Category", "Playback")]
    [FfmpegFact]
    public async Task Plays_hevc_aac_mpegts_to_end()
    {
        // Once open, the file holds reads from half way, so playback stops where the media before that runs out. (Open
        // itself reads most of a TS file to probe it, so the hold is set after it.)
        var file = new StallableSource(SyntheticClips.HevcAacTs());
        using var source = GuardedOpen.Open(file, await PlaybackEnvironment.DetectAsync());
        long openedAt = file.Position;
        file.StallFrom(file.Length / 2);

        Assert.Equal("hevc", source.Video?.CodecName);
        Assert.Equal("aac", source.Audio?.CodecName);
        // TS timestamps start late (about 1.4 s here): the first Starting reports that as the actual start, not 0.
        Assert.InRange(source.StartPosition.TotalSeconds, 1.0, 2.0);
        int starts = 0;
        source.StartReported = _ => Interlocked.Increment(ref starts);
        long servedEndTicks = 0;
        var served = new ConcurrentQueue<MarqueeSource.ServedSample>();
        source.SampleServed = s =>
        {
            served.Enqueue(s);
            long end = (s.Timestamp + s.Duration - source.StartPosition).Ticks;
            long seen;
            while (end > (seen = Interlocked.Read(ref servedEndTicks)) &&
                   Interlocked.CompareExchange(ref servedEndTicks, end, seen) != seen) { }
        };
        TimeSpan drainedAt = default, servedEnd = default;

        // Paused once the position reaches 1 s, then resumed: exercises a second Starting request.
        var result = await PlayAsync(source, pauseAt: TimeSpan.FromSeconds(1), whilePlaying: async session =>
        {
            // Playback uses up the media served before the stall and the player buffers: its position is then within the
            // served media, on the 0-based timeline. On the raw timestamps it would be ~1.4 s further on.
            await Guard.WaitUntilAsync(
                () => file.HeldCalls >= 1 && source.IsStarved && session.PlaybackState == MediaPlaybackState.Buffering,
                $"playback draining to the stall (Open ended at {openedAt} of {file.Length})");
            drainedAt = session.Position;
            servedEnd = TimeSpan.FromTicks(Interlocked.Read(ref servedEndTicks)); // fixed: nothing more until the release
            file.Release();
        });

        // AssertPlayedToEnd also bounds the end position above.
        AssertPlayedToEnd(source, result);
        // The 0-based timeline, exactly, on what Media Foundation was handed: every sample carries its stream time minus
        // the start, and the earliest first sample of the streams is at 0.
        var all = served.ToArray();
        Assert.All(all, s => Assert.Equal(s.Timestamp - source.StartPosition, s.MediaTimestamp));
        Assert.Equal(TimeSpan.Zero, all.GroupBy(s => s.Stream).Min(g => g.First().MediaTimestamp));
        // End to end, through the player's own position. Only bounded above: the player cannot have played past what it was served. (It starts buffering with up to its
        // BufferTime still queued, so how far below is its own business.)
        Assert.True(drainedAt <= servedEnd + TimeSpan.FromSeconds(0.1),
            $"position {drainedAt} when playback ran out of the media served to {servedEnd}: {result}");
        // The resume (no new start position) carries on from the pause without reporting a start.
        Assert.True(result.PausedPosition is { } paused && paused >= TimeSpan.FromSeconds(1) && paused <= result.PausedServedEnd,
            $"position at pause: {result}");
        Assert.True(result.ResumedPosition > result.PausedPosition, $"resume did not carry on from the pause: {result}");
        Assert.Equal(0, Volatile.Read(ref starts));
    }

    [FfmpegFact]
    public async Task The_end_of_a_pcm_lane_carries_the_drained_audio()
    {
        // No Dolby decoder: the E-AC-3 track goes through FFmpeg's decoder to PCM. Nobody plays the source, so the test
        // takes both lanes' samples itself, to the end; the audio served must reach the track's own end within one frame.
        var path = SyntheticClips.HevcEac3Mkv();
        using var source = GuardedOpen.Open(new FileByteSource(path), new PlaybackEnvironment(false, false));
        var audio = source.Audio!.Index;

        TimeSpan first = TimeSpan.MaxValue, end = TimeSpan.Zero, oneFrame = TimeSpan.Zero;
        using (var file = new FileByteSource(path))
        using (var demuxer = MediaDemuxer.Open(file))
        {
            while (demuxer.TryReadPacket(out var p))
            {
                if (p.StreamIndex != audio) continue;
                if (p.Timestamp < first) first = p.Timestamp;
                if (p.Timestamp + p.Duration > end) end = p.Timestamp + p.Duration;
                if (p.Duration > oneFrame) oneFrame = p.Duration;
            }
        }
        Assert.True(oneFrame > TimeSpan.Zero);

        var video = Task.Run(async () => { while (await source.TakeQueuedAsync(source.Video!.Index) is not null) { } });
        var total = TimeSpan.Zero;
        var servedEnd = TimeSpan.Zero;
        while (await source.TakeQueuedAsync(audio).WaitAsync(Guard.HangGuard) is { } sample)
        {
            total += sample.Duration;
            if (sample.Timestamp + sample.Duration > servedEnd) servedEnd = sample.Timestamp + sample.Duration;
        }
        await video.WaitAsync(Guard.HangGuard);

        Assert.True(total >= end - first - oneFrame, $"PCM {total} for a track {first}..{end}");
        Assert.True(servedEnd >= end - oneFrame, $"PCM served to {servedEnd} for a track ending at {end}");
    }

    [FfmpegFact]
    public void Start_position_is_zero_for_a_file_that_starts_at_zero()
    {
        using var source = GuardedOpen.Open(
            new FileByteSource(SyntheticClips.HevcEac3Mkv()), new PlaybackEnvironment(false, false));

        Assert.Equal(TimeSpan.Zero, source.StartPosition);
    }

    [Trait("Category", "Playback")]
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
        using var source = GuardedOpen.Open(new FileByteSource(path), env, audio => new PcmDecoder(audio), budget);

        var result = await PlayAsync(source, length);

        AssertPlayedToEnd(source, result, length, audioLength: TimeSpan.FromSeconds(15));
        Assert.True(source.LastAudioTimestampServed >= TimeSpan.FromSeconds(14),
            $"audio was not played to its own end at 15 s (last {source.LastAudioTimestampServed}): {result}");
        Assert.Contains(result.Logs, l => l.Contains($"stream {source.Audio!.Index} ended", StringComparison.Ordinal));
    }

    [Trait("Category", "Playback")]
    [FfmpegFact]
    public async Task Lagging_audio_is_not_ended_early()
    {
        // Audio muxed 12 s behind the video is always more than 10 s stale, but with the real budget it never causes
        // pressure, so it must be served to the end.
        var length = TimeSpan.FromSeconds(30);
        var env = await PlaybackEnvironment.DetectAsync();
        using var source = GuardedOpen.Open(new FileByteSource(SyntheticClips.LaggingAudioMkv()), env);

        var result = await PlayAsync(source, length);

        AssertPlayedToEnd(source, result, length);
        Assert.True(source.LastAudioTimestampServed - source.StartPosition >= length - TimeSpan.FromSeconds(1),
            $"audio stopped early (last {source.LastAudioTimestampServed}): {result}");
        Assert.DoesNotContain(result.Logs, l => l.Contains(" ended", StringComparison.Ordinal));
    }

    [Trait("Category", "Playback")]
    [FfmpegFact]
    public async Task Source_failure_mid_playback_ends_cleanly_with_a_log()
    {
        var path = SyntheticClips.HevcEac3Mkv();
        var failAt = new FileInfo(path).Length / 2;
        using var source = GuardedOpen.Open(
            new FailingSource(new FileByteSource(path), failAt), new PlaybackEnvironment(false, false));

        var result = await PlayAsync(source);

        Assert.True(result.Failure is null, $"MediaFailed: {result}");
        Assert.True(result.Ended, $"playback did not end after the source failed: {result}");
        Assert.Contains(result.Logs, l => l.Contains("injected failure", StringComparison.Ordinal));
    }

    [FfmpegFact]
    public void Dispose_stops_a_blocked_pump()
    {
        // Nobody consumes, so the pump fills its queues and waits (for room, or parked at the end). Nothing but Dispose
        // can end that wait, so the pump exiting proves Dispose stopped it.
        var source = new TrackingSource(new FileByteSource(SyntheticClips.HevcEac3Mkv()));
        var marquee = GuardedOpen.Open(source, new PlaybackEnvironment(false, false));
        Guard.WaitUntil(() => marquee.IsPumpIdle, "the pump filling its queues");
        Assert.False(marquee.PumpExited.IsCompleted);

        Guard.Completed(Task.Run(marquee.Dispose), "Dispose");

        Guard.Completed(marquee.PumpExited, "the pump thread exiting");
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
