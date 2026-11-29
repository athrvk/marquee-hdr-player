using System.Collections.Concurrent;
using System.Diagnostics;
using Marquee.Core.IO;
using Marquee.Core.Playback;
using Marquee.Core.Tests.Fixtures;
using Marquee.Core.Tests.IO;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace Marquee.Core.Tests.Playback;

/// <summary>Seeking through the pump, driven the way the app does it: <c>PlaybackSession.Position</c> on a real MediaPlayer.</summary>
public class SeekTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Gop = TimeSpan.FromSeconds(2);

    /// <summary>A muted, headless player on a source, with the counters and events the seek tests check.</summary>
    private sealed class Session : IDisposable
    {
        private readonly MediaPlayer _player;
        private readonly TaskCompletionSource _playing = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ConcurrentQueue<string> _logs = new();
        private TaskCompletionSource<TimeSpan>? _seekCompleted;
        private int _frames;
        private int _ended;
        private string? _failure;

        public Session(MarqueeSource source)
        {
            Source = source;
            source.Log += _logs.Enqueue;
            _player = new MediaPlayer { IsMuted = true, AutoPlay = false, IsVideoFrameServerEnabled = source.Video is not null };
            _player.VideoFrameAvailable += (_, _) => Interlocked.Increment(ref _frames);
            _player.MediaEnded += (_, _) => Interlocked.Increment(ref _ended);
            _player.MediaFailed += (_, e) => Volatile.Write(ref _failure, $"{e.Error} 0x{e.ExtendedErrorCode?.HResult ?? 0:X8} {e.ErrorMessage}");
            _player.PlaybackSession.PlaybackStateChanged += (s, _) =>
            {
                if (s.PlaybackState == MediaPlaybackState.Playing) _playing.TrySetResult();
            };
            _player.PlaybackSession.SeekCompleted += (s, _) => Volatile.Read(ref _seekCompleted)?.TrySetResult(s.Position);
            _player.Source = MediaSource.CreateFromMediaStreamSource(source.Mss);
        }

        public MarqueeSource Source { get; }
        public ConcurrentQueue<string>? Log { get; set; }
        public IReadOnlyCollection<string> Logs => _logs;
        public int Frames => Volatile.Read(ref _frames);
        public int EndedCount => Volatile.Read(ref _ended);
        public string? Failure => Volatile.Read(ref _failure);
        public TimeSpan Position => _player.PlaybackSession.Position;
        public MediaPlaybackSession PlaybackSession => _player.PlaybackSession;

        public override string ToString() =>
            $"position={Position} frames={Frames} video samples={Source.VideoSamplesServed} audio samples={Source.AudioSamplesServed} " +
            $"ended={EndedCount} failure={Failure ?? "none"} log=[{string.Join(" | ", _logs)}] served (last 300)=[{string.Join(" ", ((IEnumerable<string>?)Log ?? []).TakeLast(300))}]";

        public async Task PlayAsync()
        {
            _player.Play();
            await _playing.Task.WaitAsync(Wait);
        }

        public void Play() => _player.Play();

        public void Pause() => _player.Pause();

        /// <summary>Sets the position and returns the position Media Foundation reports when the seek completes.</summary>
        public async Task<TimeSpan> SeekAsync(TimeSpan target)
        {
            var completed = new TaskCompletionSource<TimeSpan>(TaskCreationOptions.RunContinuationsAsynchronously);
            Volatile.Write(ref _seekCompleted, completed);
            _player.PlaybackSession.Position = target;
            var position = await completed.Task.WaitAsync(Wait);
            Volatile.Write(ref _seekCompleted, null);
            return position;
        }

        public async Task<bool> WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
        {
            var watch = Stopwatch.StartNew();
            while (watch.Elapsed < timeout)
            {
                if (condition()) return true;
                await Task.Delay(20);
            }
            return condition();
        }

        public void Dispose()
        {
            _player.Pause();
            _player.Source = null;
            _player.Dispose();
        }
    }

    [FfmpegFact]
    public async Task Twenty_random_seeks_each_land_within_one_gop()
    {
        var env = await PlaybackEnvironment.DetectAsync();
        using var source = MarqueeSource.Open(new FileByteSource(SyntheticClips.HevcEac3LongMkv()), env);
        Assert.True(source.Mss.CanSeek);
        using var session = new Session(source);
        await session.PlayAsync();

        var random = new Random(6);
        for (int i = 0; i < 20; i++)
        {
            var target = TimeSpan.FromSeconds(Math.Round(random.NextDouble() * 57, 3));
            int frames = session.Frames;
            int audio = source.AudioSamplesServed;

            var landed = await session.SeekAsync(target);

            Assert.True(landed >= target - Gop && landed <= target + TimeSpan.FromSeconds(0.5),
                $"seek {i} to {target} landed at {landed}: {session}");
            Assert.True(await session.WaitUntilAsync(
                    () => session.Frames >= frames + 10 && source.AudioSamplesServed > audio, Wait),
                $"seek {i} to {target}: playback did not go on: {session}");
            Assert.True(session.Position >= target - Gop, $"seek {i} to {target}: position {session.Position}: {session}");
            Assert.True(session.Failure is null, $"seek {i}: {session}");
        }
    }

    [FfmpegFact]
    public async Task Seek_to_end_and_past_duration_clamps_without_hanging()
    {
        var env = await PlaybackEnvironment.DetectAsync();
        using var source = MarqueeSource.Open(new FileByteSource(SyntheticClips.HevcEac3Mkv()), env);
        using var session = new Session(source);
        await session.PlayAsync();
        var duration = source.Mss.Duration;

        // To the end: clamped to a second before it, so there is something to show, then it ends.
        await session.SeekAsync(duration);
        Assert.True(await session.WaitUntilAsync(() => session.EndedCount == 1, Wait), $"did not end after seeking to the end: {session}");

        // Past the end, after the end: the pump parked at the end, and the seek still runs and ends again.
        await session.SeekAsync(duration + TimeSpan.FromSeconds(10));
        session.Play();
        Assert.True(await session.WaitUntilAsync(() => session.EndedCount == 2, Wait), $"did not end after seeking past the end: {session}");

        // And back into the file: it plays again.
        int frames = session.Frames;
        var landed = await session.SeekAsync(TimeSpan.FromSeconds(2));
        session.Play();
        Assert.InRange(landed, TimeSpan.Zero, TimeSpan.FromSeconds(2.5));
        Assert.True(await session.WaitUntilAsync(() => session.Frames >= frames + 10 && session.Position > TimeSpan.FromSeconds(2.2), Wait),
            $"did not play after seeking back: {session}");
        Assert.True(session.Failure is null, session.ToString());
    }

    [FfmpegFact]
    public async Task SeekLanded_fires_once_per_seek_with_the_actual_start_within_one_gop()
    {
        var env = await PlaybackEnvironment.DetectAsync();
        using var source = MarqueeSource.Open(new FileByteSource(SyntheticClips.HevcEac3LongMkv()), env);
        var landings = new ConcurrentQueue<(TimeSpan Target, TimeSpan Actual)>();
        source.SeekLanded += (t, a) => landings.Enqueue((t, a));
        source.SeekLanded += (_, _) => throw new InvalidOperationException("a faulty subscriber must not break seeking");
        using var session = new Session(source);
        await session.PlayAsync();
        Assert.Empty(landings); // the initial start is not a seek

        var target = TimeSpan.FromSeconds(21.3);
        await session.SeekAsync(target);
        Assert.True(await session.WaitUntilAsync(() => landings.Count == 1, Wait), session.ToString());
        Assert.True(landings.TryPeek(out var landing));
        Assert.Equal(target, landing.Target);
        Assert.True(landing.Actual <= landing.Target && landing.Actual >= landing.Target - Gop,
            $"target {landing.Target}, actual {landing.Actual}");

        session.Pause();
        session.Play();
        await Task.Delay(500);
        Assert.Single(landings); // a resume is not a seek
    }

    [FfmpegFact]
    public async Task Resume_after_pause_does_not_rereport_start()
    {
        var env = await PlaybackEnvironment.DetectAsync();
        using var source = MarqueeSource.Open(new FileByteSource(SyntheticClips.HevcEac3LongMkv()), env);
        int starts = 0;
        source.StartReported = _ => Interlocked.Increment(ref starts);
        using var session = new Session(source);
        await session.PlayAsync();
        await session.SeekAsync(TimeSpan.FromSeconds(20));
        await Task.Delay(1000);
        int startsBefore = Volatile.Read(ref starts);

        session.Pause();
        await Task.Delay(1000);
        var paused = session.Position;
        session.Play();
        await Task.Delay(500);
        var resumed = session.Position;

        Assert.Equal(startsBefore, Volatile.Read(ref starts)); // the resume reported no start: no seek
        Assert.True(resumed >= paused && resumed <= paused + TimeSpan.FromSeconds(1.5),
            $"paused at {paused}, resumed at {resumed}: {session}");
        Assert.InRange(paused, TimeSpan.FromSeconds(19), TimeSpan.FromSeconds(23));
        Assert.True(session.Failure is null, session.ToString());
    }

    [FfmpegFact]
    public async Task Seek_while_paused_plays_on_from_the_new_position()
    {
        // ← / → while paused: Media Foundation holds requests from before the seek; answering them empty must not
        // end either stream.
        foreach (var env in new[] { await PlaybackEnvironment.DetectAsync(), new PlaybackEnvironment(false, false) })
        {
            using var source = MarqueeSource.Open(new FileByteSource(SyntheticClips.HevcEac3LongMkv()), env);
            using var session = new Session(source);
            await session.PlayAsync();
            await Task.Delay(1000);
            session.Pause();
            await Task.Delay(500);

            var landed = await session.SeekAsync(TimeSpan.FromSeconds(30.5));
            await Task.Delay(300);
            int frames = session.Frames, audio = source.AudioSamplesServed;
            session.Play();

            Assert.True(await session.WaitUntilAsync(
                    () => session.Frames >= frames + 10 && source.AudioSamplesServed > audio + 10 && session.Position > landed + TimeSpan.FromSeconds(0.5),
                    Wait),
                $"did not play on after a seek while paused ({env}): {session}");
            Assert.InRange(landed, TimeSpan.FromSeconds(28.5), TimeSpan.FromSeconds(31));
            Assert.InRange(session.Position, TimeSpan.FromSeconds(28.5), TimeSpan.FromSeconds(33));
            Assert.Equal(0, session.EndedCount);
            Assert.True(session.Failure is null, session.ToString());
            Assert.Contains(session.Logs, l => l.Contains("seek to", StringComparison.Ordinal));
        }
    }

    [FfmpegFact]
    public async Task Rapid_back_to_back_seeks_settle_without_a_stale_sample()
    {
        // Held-down ← / →: position changes ~100 ms apart, each before the last one finished.
        foreach (var env in new[] { await PlaybackEnvironment.DetectAsync(), new PlaybackEnvironment(false, false) })
        {
            using var source = MarqueeSource.Open(new FileByteSource(SyntheticClips.HevcEac3LongMkv()), env);
            var served = new ConcurrentQueue<(int Epoch, MarqueeSource.ServedSample Sample)>();
            var starts = new ConcurrentQueue<TimeSpan>();
            int epoch = 0;
            source.StartReported = t =>
            {
                starts.Enqueue(t);
                Interlocked.Increment(ref epoch);
            };
            source.SampleServed = s => served.Enqueue((Volatile.Read(ref epoch), s));
            using var session = new Session(source);
            await session.PlayAsync();
            await Task.Delay(1000);

            foreach (var seconds in new[] { 40, 30, 20, 30, 40 })
            {
                session.PlaybackSession.Position = TimeSpan.FromSeconds(seconds);
                await Task.Delay(100);
            }
            Assert.True(await session.WaitUntilAsync(() => !starts.IsEmpty, Wait), $"no seek reached the source ({env}): {session}");
            await Task.Delay(500); // let the last seek settle
            int frames = session.Frames, audio = source.AudioSamplesServed;

            Assert.True(await session.WaitUntilAsync(() => session.Frames >= frames + 10 && source.AudioSamplesServed > audio + 10, Wait),
                $"frames did not resume after the last seek ({env}): {session}");
            Assert.InRange(session.Position, TimeSpan.FromSeconds(37), TimeSpan.FromSeconds(48));
            Assert.Equal(0, session.EndedCount);
            Assert.True(session.Failure is null, $"({env}) {session}");

            // No sample from before a seek once its start was reported: in each epoch video starts at that epoch's start.
            var reported = starts.ToArray();
            var video = served.Where(s => s.Sample.Stream == source.Video!.Index).ToArray();
            foreach (var (e, sample) in video.Where(s => s.Epoch >= 1 && s.Epoch <= reported.Length))
                Assert.True(sample.Timestamp >= reported[e - 1],
                    $"epoch {e}: video sample at {sample.Timestamp} before the reported start {reported[e - 1]} ({env})");
            var last = video.Where(s => s.Epoch == reported.Length).Select(s => s.Sample).First();
            Assert.True(last.IsKeyframe && last.Timestamp == reported[^1],
                $"first video sample after the last seek is at {last.Timestamp} (key={last.IsKeyframe}), start {reported[^1]} ({env})");
        }
    }

    [FfmpegFact]
    public async Task Audio_only_seek_lands_within_1s()
    {
        // Both routes: compressed to Windows (when the Dolby decoder is present) and decoded to PCM by FFmpeg.
        foreach (var env in new[] { await PlaybackEnvironment.DetectAsync(), new PlaybackEnvironment(false, false) })
        {
            using var source = MarqueeSource.Open(new FileByteSource(SyntheticClips.Eac3OnlyMkv()), env);
            var reported = new TaskCompletionSource<TimeSpan>(TaskCreationOptions.RunContinuationsAsynchronously);
            source.StartReported = t => reported.TrySetResult(t);
            using var session = new Session(source);
            await session.PlayAsync();

            var target = TimeSpan.FromSeconds(4);
            var landed = await session.SeekAsync(target);
            var start = await reported.Task.WaitAsync(Wait);

            Assert.True((start - target).Duration() <= TimeSpan.FromSeconds(1), $"reported start {start} for {target} ({env}): {session}");
            Assert.True((landed - target).Duration() <= TimeSpan.FromSeconds(1), $"landed at {landed} for {target} ({env}): {session}");
            int audio = source.AudioSamplesServed;
            Assert.True(await session.WaitUntilAsync(() => source.AudioSamplesServed > audio + 5, Wait), $"no audio after the seek: {session}");
            Assert.True(session.Failure is null, session.ToString());
        }
    }

    [FfmpegFact]
    public async Task First_video_sample_after_seek_is_a_keyframe_at_the_reported_start()
    {
        // Both audio routes: with PCM the sample straddling the start is trimmed, so no audio at all is before it.
        foreach (var env in new[] { await PlaybackEnvironment.DetectAsync(), new PlaybackEnvironment(false, false) })
        {
            using var source = MarqueeSource.Open(new FileByteSource(SyntheticClips.HevcEac3LongMkv()), env);
            var served = new ConcurrentQueue<(int Epoch, MarqueeSource.ServedSample Sample)>();
            int epoch = 0;
            TimeSpan reported = TimeSpan.MinValue;
            source.StartReported = t =>
            {
                reported = t;
                Interlocked.Increment(ref epoch);
            };
            source.SampleServed = s => served.Enqueue((Volatile.Read(ref epoch), s));
            using var session = new Session(source);
            await session.PlayAsync();
            await Task.Delay(1000);

            await session.SeekAsync(TimeSpan.FromSeconds(31.3));
            int audio = source.AudioSamplesServed;
            Assert.True(await session.WaitUntilAsync(() => source.AudioSamplesServed > audio + 10 && source.VideoSamplesServed > 30, Wait));

            Assert.Equal(1, Volatile.Read(ref epoch));
            Assert.Equal(TimeSpan.FromSeconds(30), reported); // the keyframe at or before 31.3 s
            var after = served.Where(s => s.Epoch == 1).Select(s => s.Sample).ToArray();
            var firstVideo = after.First(s => s.Stream == source.Video!.Index);
            Assert.True(firstVideo.IsKeyframe, $"first video sample after the seek at {firstVideo.Timestamp} is not a keyframe ({env})");
            Assert.Equal(reported, firstVideo.Timestamp);
            Assert.All(after.Where(s => s.Stream == source.Video!.Index), s => Assert.True(s.Timestamp >= reported));
            var audioAfter = after.Where(s => s.Stream == source.Audio!.Index).ToArray();
            Assert.NotEmpty(audioAfter);
            Assert.All(audioAfter, s => Assert.True(s.Timestamp + s.Duration > reported,
                $"audio sample at {s.Timestamp} ({s.Duration}) ends before the start {reported} ({env})"));
            if (!env.DolbyDecoderPresent)
                Assert.All(audioAfter, s => Assert.True(s.Timestamp >= reported, $"PCM sample at {s.Timestamp} before the start ({env})"));
            Assert.True(session.Failure is null, session.ToString());
        }
    }

    [FfmpegFact]
    public async Task Seek_in_a_file_that_starts_late_uses_the_zero_based_timeline()
    {
        // MPEG-TS timestamps start at about 1.4 s; positions (and seek targets) count from the first sample.
        var env = await PlaybackEnvironment.DetectAsync();
        using var source = MarqueeSource.Open(new FileByteSource(SyntheticClips.HevcAacTs()), env);
        Assert.InRange(source.StartPosition.TotalSeconds, 1.0, 2.0);
        var reported = new TaskCompletionSource<TimeSpan>(TaskCreationOptions.RunContinuationsAsynchronously);
        source.StartReported = t => reported.TrySetResult(t);
        using var session = new Session(source);
        await session.PlayAsync();
        Assert.True(session.Position < TimeSpan.FromSeconds(1), $"the timeline does not start at 0: {session}");

        var target = TimeSpan.FromSeconds(4);
        var landed = await session.SeekAsync(target);
        var start = await reported.Task.WaitAsync(Wait); // the keyframe's own timestamp

        // MPEG-TS seeks by timestamp search, not an index, so it may land on the keyframe after the target.
        Assert.InRange(landed, target - Gop, target + Gop);
        Assert.True((start - source.StartPosition - landed).Duration() < TimeSpan.FromMilliseconds(100),
            $"reported {start} (stream time) but landed at {landed}: {session}");
        int frames = session.Frames;
        Assert.True(await session.WaitUntilAsync(() => session.Frames >= frames + 10, Wait), session.ToString());
        Assert.True(session.Failure is null, session.ToString());
    }

    [FfmpegFact]
    public Task Seek_during_an_http_stall_resumes_from_the_new_position() => SeekDuringStallAsync(pausedFirst: false);

    [FfmpegFact]
    public Task Seek_while_paused_during_an_http_stall_plays_on_after_play() => SeekDuringStallAsync(pausedFirst: true);

    /// <summary>
    /// The pump is blocked in a read behind a server stall and Media Foundation has requests pending (starved), then a
    /// seek, optionally while paused (the spec's "repeat while paused and right after a seek"); the requests from
    /// before the seek are answered empty, and playback must go on from the new position on both streams.
    /// </summary>
    private static async Task SeekDuringStallAsync(bool pausedFirst)
    {
        var bytes = File.ReadAllBytes(SyntheticClips.HevcEac3LongMkv());
        long pauseAt = bytes.Length / 20; // about 3 s in: reached while the pump is still filling its queues
        var handler = new FakeHttpHandler(bytes) { PauseAt = pauseAt, PauseFor = TimeSpan.FromSeconds(8) };
        var options = new ResilienceOptions(
            StallTimeout: TimeSpan.FromMilliseconds(500),
            Backoff: [TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(200)],
            GiveUpAfter: TimeSpan.FromSeconds(30),
            ReadAheadBytes: 128 * 1024);
        var http = new ResilientHttpSource(new Uri("http://example.test/clip.mkv"), options, handler);
        var env = await PlaybackEnvironment.DetectAsync();
        using var source = MarqueeSource.Open(new ReadAheadSource(http, options.ReadAheadBytes), env);
        Assert.True(source.Mss.CanSeek);
        var servedLog = new ConcurrentQueue<string>();
        var clock = Stopwatch.StartNew();
        source.SampleServed = s => servedLog.Enqueue($"{clock.ElapsedMilliseconds}:{s.Stream}:{s.Timestamp.TotalSeconds:0.###}{(s.IsKeyframe ? "K" : "")}");
        using var session = new Session(source);
        session.Log = servedLog;
        await session.PlayAsync();

        // Wait for the stall to reach the player: the queues drained, nothing served for a while, the pump in a read.
        Assert.True(await session.WaitUntilAsync(() => handler.PauseEndsAt is not null, Wait), $"the stall never began: {session}");
        int lastServed = -1;
        var quiet = Stopwatch.StartNew();
        Assert.True(await session.WaitUntilAsync(() =>
        {
            int served = source.VideoSamplesServed;
            if (served != lastServed) { lastServed = served; quiet.Restart(); }
            return quiet.Elapsed > TimeSpan.FromMilliseconds(600);
        }, Wait), $"playback never starved: {session}");
        long pauseEnds = handler.PauseEndsAt!.Value;
        Assert.True(Environment.TickCount64 < pauseEnds - 2000, "too little of the stall left to seek in");

        if (pausedFirst)
        {
            session.Pause();
            await Task.Delay(300);
        }
        var target = TimeSpan.FromSeconds(40);
        int requests = handler.RequestCount;
        int framesAtSeek = session.Frames;
        var seek = session.SeekAsync(target);

        // The pump is interrupted at once, mid-stall: the demuxer's seek asks for a new range (Matroska reads its cues
        // at the end of the file first) while the server is still stalled.
        Assert.True(await session.WaitUntilAsync(
                () => handler.RangeStarts.Skip(requests).Any(start => start > pauseAt + 64 * 1024), TimeSpan.FromSeconds(1)),
            $"no new range request within 1 s of the seek: range starts [{string.Join(", ", handler.RangeStarts)}]: {session}");
        Assert.True(Environment.TickCount64 < pauseEnds, "the stall ended before the seek reached the server");

        // When the server comes back, playback goes on from the new position within 2 s.
        var landed = await seek;
        long completedAt = Environment.TickCount64;
        Assert.True(completedAt - pauseEnds < 2000, $"the seek completed {completedAt - pauseEnds} ms after the stall ended: {session}");
        Assert.InRange(landed, target - Gop, target + TimeSpan.FromSeconds(0.5));
        if (pausedFirst) session.Play();
        int frames = session.Frames;
        Assert.True(await session.WaitUntilAsync(() => session.Frames >= frames + 10, TimeSpan.FromSeconds(2)),
            $"no frames within 2 s of the seek (frames at the seek {framesAtSeek}, at its completion {frames}; state {session.PlaybackSession.PlaybackState}): {session}");
        Assert.InRange(session.Position, target - Gop, target + TimeSpan.FromSeconds(3));
        int audio = source.AudioSamplesServed;
        Assert.True(await session.WaitUntilAsync(() => source.AudioSamplesServed > audio + 10, TimeSpan.FromSeconds(2)),
            $"no audio after the seek: {session}");
        // The requests Media Foundation had pending during the stall were from before the seek: answered empty (not
        // with the new position's keyframe), and neither stream ended because of it.
        Assert.Contains(session.Logs, l => l.Contains("request from before a seek", StringComparison.Ordinal));
        Assert.Equal(0, session.EndedCount);
        Assert.True(session.Failure is null, session.ToString());
        Assert.IsNotType<SourceState.Failed>(source.SourceState);
    }

    /// <summary>A file source whose reads and seeks can be made to hang, like a server that stopped responding.</summary>
    private sealed class StallableSource(string path) : IByteSource
    {
        private readonly FileByteSource _inner = new(path);
        private volatile bool _stalled;
        private volatile bool _interrupted;

        public bool Stalled { get => _stalled; set => _stalled = value; }
        public long Length => _inner.Length;
        public bool CanSeek => _inner.CanSeek;
        public long Position => _inner.Position;

        private void Gate()
        {
            while (_stalled)
            {
                if (_interrupted) throw new ReadInterruptedException();
                Thread.Sleep(10);
            }
        }

        public int Read(Span<byte> buffer)
        {
            Gate();
            return _inner.Read(buffer);
        }

        public long Seek(long offset)
        {
            Gate();
            return _inner.Seek(offset);
        }

        public void InterruptRead() => _interrupted = true;
        public void ClearInterrupt() => _interrupted = false;
        public void Dispose() => _inner.Dispose();
    }

    [FfmpegFact]
    public async Task Skips_during_a_stalled_seek_coalesce_into_one_seek_to_the_cumulative_target()
    {
        // → presses (spaced, then a held-key burst) while the server is stalled behind the first seek: Media Foundation
        // serialises Starting behind the outstanding deferral. The presses only move the queued target; once the in-flight
        // seek lands, one seek goes to the cumulative target. (Media Foundation happens to collapse queued Position sets
        // itself today; the coalescer doesn't rely on it, and sets one Position instead of one per press.)
        var env = await PlaybackEnvironment.DetectAsync();
        var file = new StallableSource(SyntheticClips.HevcEac3LongMkv());
        using var source = MarqueeSource.Open(file, env);
        var starts = new ConcurrentQueue<(long Tick, TimeSpan Start)>();
        var landings = new ConcurrentQueue<(long Tick, TimeSpan Target, TimeSpan Actual, TimeSpan Position)>();
        source.StartReported = t => starts.Enqueue((Environment.TickCount64, t - source.StartPosition));
        using var session = new Session(source);
        var positions = new ConcurrentQueue<string>();
        session.PlaybackSession.SeekCompleted += (s, _) => positions.Enqueue($"{Environment.TickCount64}:SeekCompleted pos={s.Position.TotalSeconds:0.###}");

        var sets = new ConcurrentQueue<(long Tick, TimeSpan Target)>();
        void SetPosition(TimeSpan target)
        {
            sets.Enqueue((Environment.TickCount64, target));
            session.PlaybackSession.Position = target;
        }

        // --- the skip driver under test: MainWindow's, a press on this thread, the queued seek set from the landing ---
        var skips = new SkipCoalescer(TimeProvider.System);
        void Press(TimeSpan delta)
        {
            var ps = session.PlaybackSession;
            if (skips.Press(delta, ps.Position, ps.NaturalDuration) is { } target) SetPosition(target);
        }
        source.SeekLanded += (t, a) =>
        {
            landings.Enqueue((Environment.TickCount64, t, a, session.PlaybackSession.Position));
            if (skips.OnLanded() is { } next) _ = Task.Run(() => SetPosition(next)); // MainWindow marshals it to the UI thread
        };
        // --- end of the driver ---

        await session.PlayAsync();
        await Task.Delay(1000);
        file.Stalled = true;
        await Task.Delay(300);
        var baseline = session.Position;
        var step = TimeSpan.FromSeconds(10);
        Press(step);
        for (int i = 0; i < 3; i++)
        {
            await Task.Delay(700); // further apart than any "recent press" window
            Press(step);
        }
        for (int i = 0; i < 10; i++) // a burst like held keys (auto-repeat), netting zero
        {
            Press(step);
            await Task.Delay(30);
            Press(-step);
            await Task.Delay(30);
        }
        var cumulative = baseline + step * 4;
        await Task.Delay(500);
        Assert.Empty(starts); // still stalled: nothing reported yet
        // While the seek is in flight a press sets no new Position: only the first press did.
        Assert.True(sets.Count == 1, $"{sets.Count} Position sets while the first seek was in flight: [{Describe()}]");

        file.Stalled = false; // the server is back
        Assert.True(await session.WaitUntilAsync(() => landings.Any(l => (cumulative - l.Actual) is var d && d >= -TimeSpan.FromSeconds(0.5) && d <= Gop), Wait),
            $"no landing within one GOP of {cumulative}: landings [{Describe()}]: {session}");
        await Task.Delay(1500); // nothing replayed late
        Assert.True(starts.Count <= 2, $"{starts.Count} seeks after the stall, expected the in-flight one and at most one more: [{Describe()}]");
        var last = landings.Last();
        Assert.True(last.Actual >= cumulative - Gop && last.Actual <= cumulative + TimeSpan.FromSeconds(0.5),
            $"the last landing {last.Actual} is not within one GOP of {cumulative}: [{Describe()}]");
        int frames = session.Frames;
        Assert.True(await session.WaitUntilAsync(() => session.Frames >= frames + 10, Wait), $"no frames after the stall: {session}");
        Assert.InRange(session.Position, cumulative - Gop, cumulative + TimeSpan.FromSeconds(3));
        Assert.True(session.Failure is null, session.ToString());

        string Describe() =>
            $"baseline {baseline}; starts {string.Join(", ", starts.Select(s => $"{s.Tick}:{s.Start.TotalSeconds:0.###}"))}; " +
            $"landings {string.Join(", ", landings.Select(l => $"{l.Tick}:{l.Target.TotalSeconds:0.###}->{l.Actual.TotalSeconds:0.###} pos={l.Position.TotalSeconds:0.###}"))}; " +
            $"{string.Join(", ", positions)}; sets {string.Join(", ", sets.Select(x => $"{x.Tick}:{x.Target.TotalSeconds:0.###}"))}";
    }

    /// <summary>A file source whose InterruptRead throws, so the pump's SeekAsync throws inside OnStarting.</summary>
    private sealed class ThrowingInterruptSource(string path) : IByteSource
    {
        private readonly FileByteSource _inner = new(path);

        public long Length => _inner.Length;
        public bool CanSeek => _inner.CanSeek;
        public long Position => _inner.Position;
        public int Read(Span<byte> buffer) => _inner.Read(buffer);
        public long Seek(long offset) => _inner.Seek(offset);
        public void InterruptRead() => throw new InvalidOperationException("interrupt failed");
        public void ClearInterrupt() { }
        public void Dispose() => _inner.Dispose();
    }

    [FfmpegFact]
    public async Task A_seek_whose_start_request_throws_still_completes_and_playback_goes_on()
    {
        // OnStarting must never leave the Starting deferral, or the new generation's wait for its reported start, hanging.
        var env = await PlaybackEnvironment.DetectAsync();
        using var source = MarqueeSource.Open(new ThrowingInterruptSource(SyntheticClips.HevcEac3LongMkv()), env);
        // ← / → wired as MainWindow does: a failed start releases the coalescer, so the keys don't wait out its timeout.
        var skips = new SkipCoalescer(TimeProvider.System);
        var failed = new ConcurrentQueue<TimeSpan>();
        int landed = 0;
        source.SeekFailed += t =>
        {
            failed.Enqueue(t);
            skips.Release("the seek's start request failed");
        };
        source.SeekFailed += _ => throw new InvalidOperationException("a faulty subscriber must not break the start request");
        source.SeekLanded += (_, _) => Interlocked.Increment(ref landed);
        using var session = new Session(source);
        await session.PlayAsync();
        await Task.Delay(500);

        var target = skips.Press(TimeSpan.FromSeconds(10), session.Position, session.PlaybackSession.NaturalDuration);
        Assert.NotNull(target);
        await session.SeekAsync(target.Value); // throws (times out) if the deferral is never completed
        Assert.Contains(session.Logs, l => l.Contains("start request failed", StringComparison.Ordinal));
        Assert.True(await session.WaitUntilAsync(() => !failed.IsEmpty, TimeSpan.FromSeconds(2)), $"no SeekFailed: {session}");
        Assert.Equal(target.Value, Assert.Single(failed));
        Assert.Equal(0, Volatile.Read(ref landed));
        Assert.Null(skips.InFlight); // released: the next press seeks at once
        Assert.NotNull(skips.Press(TimeSpan.FromSeconds(10), session.Position, session.PlaybackSession.NaturalDuration));
        int frames = session.Frames;
        Assert.True(await session.WaitUntilAsync(() => session.Frames >= frames + 10, Wait), $"no frames after the failed start request: {session}");
        Assert.True(await session.WaitUntilAsync(() => !source.IsStarved, TimeSpan.FromSeconds(2)), $"still starved: {session}");
        Assert.True(session.Failure is null, session.ToString());
    }

    [FfmpegFact]
    public async Task A_seek_stuck_behind_a_stalled_source_counts_as_starvation()
    {
        // Media Foundation waits on the Starting deferral during such a seek and asks for no samples: starvation must
        // still be signalled, or the buffering line never appears.
        var env = await PlaybackEnvironment.DetectAsync();
        var file = new StallableSource(SyntheticClips.HevcEac3LongMkv());
        using var source = MarqueeSource.Open(file, env);
        var events = new ConcurrentQueue<(long Tick, bool Starved)>();
        source.StarvationChanged += s => events.Enqueue((Environment.TickCount64, s));
        using var session = new Session(source);
        await session.PlayAsync();
        await Task.Delay(1000);

        file.Stalled = true;
        events.Clear();
        long seekAt = Environment.TickCount64;
        var seek = session.SeekAsync(TimeSpan.FromSeconds(40));

        Assert.True(await session.WaitUntilAsync(() => events.Any(e => e.Starved), TimeSpan.FromSeconds(1.5)),
            $"no starvation within 1.5 s of a seek stuck behind a stalled source: {session}");
        Assert.True(source.IsStarved);
        await Task.Delay(500);
        Assert.False(seek.IsCompleted, "the seek completed while the source was stalled");

        file.Stalled = false; // the server is back
        var landed = await seek;
        Assert.InRange(landed, TimeSpan.FromSeconds(38), TimeSpan.FromSeconds(40.5));
        int frames = session.Frames;
        Assert.True(await session.WaitUntilAsync(() => session.Frames >= frames + 10, Wait), $"no frames after the stall: {session}");
        Assert.True(await session.WaitUntilAsync(() => !source.IsStarved, TimeSpan.FromSeconds(2)), $"still starved after playback resumed: {session}");
        Assert.False(events.Last().Starved, $"events: {string.Join(", ", events.Select(e => $"{e.Tick - seekAt}:{e.Starved}"))}");
        Assert.True(session.Failure is null, session.ToString());
    }
}
