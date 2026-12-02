using System.Collections.Concurrent;
using Marquee.Core.IO;
using Marquee.Core.Playback;
using Marquee.Core.Tests.Fixtures;
using Marquee.Core.Tests.IO;
using Microsoft.Extensions.Time.Testing;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace Marquee.Core.Tests.Playback;

/// <summary>
/// Seeking through the pump, driven the way the app does it: <c>PlaybackSession.Position</c> on a real MediaPlayer.
/// Every wait is a condition under the hang guard, and every "promptly" or "only after" is shown causally: a stalled
/// source or a paused server holds until the test releases it.
/// </summary>
[Trait("Category", "Playback")]
public class SeekTests
{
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
        private long _servedEndTicks;
        private readonly ConcurrentQueue<TimeSpan> _landings = new();

        public Session(MarqueeSource source)
        {
            Source = source;
            source.Log += _logs.Enqueue;
            source.SeekLanded += (_, actual, _) => _landings.Enqueue(actual);
            var prior = source.SampleServed;
            source.SampleServed = s =>
            {
                prior?.Invoke(s);
                long end = (s.Timestamp + s.Duration - source.StartPosition).Ticks;
                long seen;
                while (end > (seen = Interlocked.Read(ref _servedEndTicks)) &&
                       Interlocked.CompareExchange(ref _servedEndTicks, end, seen) != seen) { }
            };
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

        /// <summary>The end of the latest media served so far, on Media Foundation's 0-based timeline.</summary>
        public TimeSpan ServedEnd => TimeSpan.FromTicks(Interlocked.Read(ref _servedEndTicks));

        public override string ToString() =>
            $"position={Position} frames={Frames} video samples={Source.VideoSamplesServed} audio samples={Source.AudioSamplesServed} " +
            $"served to {ServedEnd} ended={EndedCount} failure={Failure ?? "none"} state={PlaybackSession.PlaybackState} " +
            $"log=[{string.Join(" | ", _logs)}] served (last 300)=[{string.Join(" ", ((IEnumerable<string>?)Log ?? []).TakeLast(300))}]";

        public async Task PlayAsync()
        {
            _player.Play();
            await Guard.CompletedAsync(_playing.Task, $"playback starting: {this}");
        }

        public void Play() => _player.Play();

        public void Pause() => _player.Pause();

        /// <summary>Pauses and waits until the player reports Paused.</summary>
        public async Task PauseAsync()
        {
            _player.Pause();
            await UntilAsync(() => PlaybackSession.PlaybackState == MediaPlaybackState.Paused, "the player pausing");
        }

        /// <summary>
        /// The position Media Foundation reported at the latest SeekCompleted. A live read: while playing it may already
        /// have moved on, so only a test that seeks while paused compares it exactly.
        /// </summary>
        public TimeSpan SeekCompletedPosition { get; private set; }

        /// <summary>The actual starts of the seeks that landed so far, in order.</summary>
        public IReadOnlyCollection<TimeSpan> Landings => _landings;

        /// <summary>
        /// Sets the position, waits until Media Foundation completes the seek, and returns where it landed: the actual
        /// start the source reported for it (SeekLanded, raised before the seek completes). That is fixed by the content
        /// (the keyframe), unlike the player's position, which runs on in real time.
        /// </summary>
        public async Task<TimeSpan> SeekAsync(TimeSpan target)
        {
            int landings = _landings.Count;
            await SeekToAsync(target);
            Assert.True(_landings.Count > landings, $"the seek to {target} completed without landing: {this}");
            return _landings.Last();
        }

        /// <summary>Sets the position and waits until Media Foundation completes the seek (it need not land).</summary>
        public async Task SeekToAsync(TimeSpan target)
        {
            var completed = new TaskCompletionSource<TimeSpan>(TaskCreationOptions.RunContinuationsAsynchronously);
            Volatile.Write(ref _seekCompleted, completed);
            _player.PlaybackSession.Position = target;
            SeekCompletedPosition = await Guard.ResultAsync(completed.Task, $"the seek to {target} completing: {this}");
            Volatile.Write(ref _seekCompleted, null);
        }

        /// <summary>A condition wait under the hang guard; the failure message shows the session as it was then.</summary>
        public async Task UntilAsync(Func<bool> condition, string what)
        {
            var deadline = DateTime.UtcNow + Guard.HangGuard;
            while (!condition())
            {
                if (DateTime.UtcNow >= deadline) Assert.Fail($"hung: {what}: {this}");
                await Task.Delay(10);
            }
        }

        /// <summary>Waits until playback is under way: frames are presented after the start.</summary>
        public Task PlayingOnAsync(string what)
        {
            int frames = Frames;
            int audio = Source.AudioSamplesServed;
            return UntilAsync(() => Frames >= frames + 10 && (Source.Audio is null || Source.AudioSamplesServed > audio), what);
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
        using var source = GuardedOpen.Open(new FileByteSource(SyntheticClips.HevcEac3LongMkv()), env);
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

            Assert.True(landed >= target - Gop && landed <= target,
                $"seek {i} to {target} landed at {landed}: {session}");
            await session.UntilAsync(
                () => session.Frames >= frames + 10 && source.AudioSamplesServed > audio,
                $"seek {i} to {target}: playback going on");
            Assert.True(session.Position >= target - Gop, $"seek {i} to {target}: position {session.Position}: {session}");
            Assert.True(session.Failure is null, $"seek {i}: {session}");
        }
    }

    [FfmpegFact]
    public async Task Seek_to_end_and_past_duration_clamps_without_hanging()
    {
        var env = await PlaybackEnvironment.DetectAsync();
        using var source = GuardedOpen.Open(new FileByteSource(SyntheticClips.HevcEac3Mkv()), env);
        using var session = new Session(source);
        await session.PlayAsync();
        var duration = source.Mss.Duration;

        // To the end: clamped to a second before it, so there is something to show, then it ends.
        await session.SeekToAsync(duration);
        await session.UntilAsync(() => session.EndedCount == 1, "ending after seeking to the end");

        // Past the end, after the end: the pump parked at the end, and the seek still runs and ends again.
        await session.SeekToAsync(duration + TimeSpan.FromSeconds(10)); // after the end it need not reach the source
        session.Play();
        await session.UntilAsync(() => session.EndedCount == 2, "ending after seeking past the end");

        // And back into the file: it plays again.
        // Paused at the end, Media Foundation asks the source for the new start only once playback resumes.
        int frames = session.Frames;
        int landings = session.Landings.Count;
        await session.SeekToAsync(TimeSpan.FromSeconds(2));
        session.Play();
        await session.UntilAsync(() => session.Landings.Count > landings, "the seek back landing");
        Assert.InRange(session.Landings.Last(), TimeSpan.Zero, TimeSpan.FromSeconds(2));
        await session.UntilAsync(() => session.Frames >= frames + 10 && session.Position > TimeSpan.FromSeconds(2.2),
            "playing after seeking back");
        Assert.True(session.Failure is null, session.ToString());
    }

    [FfmpegFact]
    public async Task SeekLanded_fires_once_per_seek_with_the_actual_start_within_one_gop()
    {
        var env = await PlaybackEnvironment.DetectAsync();
        using var source = GuardedOpen.Open(new FileByteSource(SyntheticClips.HevcEac3LongMkv()), env);
        var landings = new ConcurrentQueue<(TimeSpan Target, TimeSpan Actual)>();
        source.SeekLanded += (t, a, _) => landings.Enqueue((t, a));
        source.SeekLanded += (_, _, _) => throw new InvalidOperationException("a faulty subscriber must not break seeking");
        using var session = new Session(source);
        await session.PlayAsync();
        Assert.Empty(landings); // the initial start is not a seek

        var target = TimeSpan.FromSeconds(21.3);
        await session.SeekAsync(target);
        await session.UntilAsync(() => landings.Count == 1, "the landing");
        Assert.True(landings.TryPeek(out var landing));
        Assert.Equal(target, landing.Target);
        Assert.True(landing.Actual <= landing.Target && landing.Actual >= landing.Target - Gop,
            $"target {landing.Target}, actual {landing.Actual}");

        // A resume is not a seek. Had it been one, its landing would come before any sample of its new position is
        // served, so playback moving on past the pause comes after it.
        await session.PauseAsync();
        var paused = session.Position;
        int served = source.VideoSamplesServed;
        session.Play();
        await session.UntilAsync(() => session.Position > paused && source.VideoSamplesServed > served + 10, "playing on after the resume");
        Assert.Single(landings);
    }

    [FfmpegFact]
    public async Task Resume_after_pause_does_not_rereport_start()
    {
        var env = await PlaybackEnvironment.DetectAsync();
        using var source = GuardedOpen.Open(new FileByteSource(SyntheticClips.HevcEac3LongMkv()), env);
        int starts = 0;
        source.StartReported = _ => Interlocked.Increment(ref starts);
        using var session = new Session(source);
        await session.PlayAsync();
        var landed = await session.SeekAsync(TimeSpan.FromSeconds(20));
        await session.UntilAsync(() => session.Position >= landed + TimeSpan.FromSeconds(0.5), "playing on after the seek");
        int startsBefore = Volatile.Read(ref starts);

        await session.PauseAsync();
        var paused = session.Position;
        int served = source.VideoSamplesServed;
        session.Play();
        // A start reported by the resume would come before any sample of a new position is served.
        await session.UntilAsync(() => session.Position > paused && source.VideoSamplesServed > served + 10, "playing on after the resume");
        var resumed = session.Position;

        Assert.Equal(1, startsBefore); // the seek's
        Assert.Equal(startsBefore, Volatile.Read(ref starts)); // the resume reported no start: no seek
        Assert.True(resumed > paused, $"paused at {paused}, resumed at {resumed}: {session}");
        Assert.True(paused >= landed, $"paused at {paused}, before the landing at {landed}: {session}");
        Assert.InRange(landed, TimeSpan.FromSeconds(20) - Gop, TimeSpan.FromSeconds(20));
        Assert.True(session.Failure is null, session.ToString());
    }

    [FfmpegFact]
    public async Task Seek_while_paused_plays_on_from_the_new_position()
    {
        // ← / → while paused: Media Foundation holds requests from before the seek; answering them empty must not
        // end either stream.
        foreach (var env in new[] { await PlaybackEnvironment.DetectAsync(), new PlaybackEnvironment(false, false) })
        {
            using var source = GuardedOpen.Open(new FileByteSource(SyntheticClips.HevcEac3LongMkv()), env);
            using var session = new Session(source);
            await session.PlayAsync();
            await session.PlayingOnAsync($"playback under way ({env})");
            await session.PauseAsync();

            var landed = await session.SeekAsync(TimeSpan.FromSeconds(30.5));
            int frames = session.Frames, audio = source.AudioSamplesServed;
            session.Play();

            await session.UntilAsync(
                () => session.Frames >= frames + 10 && source.AudioSamplesServed > audio + 10 && session.Position > landed + TimeSpan.FromSeconds(0.5),
                $"playing on after a seek while paused ({env})");
            Assert.InRange(landed, TimeSpan.FromSeconds(28.5), TimeSpan.FromSeconds(30.5));
            Assert.True(session.Position >= landed, $"({env}) {session}");
            Assert.Equal(0, session.EndedCount);
            Assert.True(session.Failure is null, session.ToString());
            Assert.Contains(session.Logs, l => l.Contains("seek to", StringComparison.Ordinal));
        }
    }

    [FfmpegFact]
    public async Task Back_to_back_seeks_behind_a_held_seek_settle_on_the_last_target_without_a_stale_sample()
    {
        // Held-down ← / →: Position sets, each before the last one finished. Made to overlap for certain: the source is
        // stalled, and the others are set only once the first seek has interrupted it (its Starting deferral is then
        // open, and it can't complete while the stall holds).
        var last = TimeSpan.FromSeconds(35); // unique among the targets: its landing is the settle point
        foreach (var env in new[] { await PlaybackEnvironment.DetectAsync(), new PlaybackEnvironment(false, false) })
        {
            var file = new StallableSource(SyntheticClips.HevcEac3LongMkv());
            using var source = GuardedOpen.Open(file, env);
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
            await session.PlayingOnAsync($"playback under way ({env})");

            file.Stall();
            int interrupts = file.Interrupts;
            session.PlaybackSession.Position = TimeSpan.FromSeconds(40);
            await session.UntilAsync(() => file.Interrupts > interrupts, $"the first seek in flight at the stalled source ({env})");
            foreach (var seconds in new[] { 30, 20 })
                session.PlaybackSession.Position = TimeSpan.FromSeconds(seconds);
            session.PlaybackSession.Position = last;
            Assert.Empty(starts); // the stall holds: nothing could land
            file.Release();

            await session.UntilAsync(
                () => starts.Any(t => t - source.StartPosition is var p && p <= last && p >= last - Gop),
                $"a landing for the last target {last} ({env})");
            await session.PlayingOnAsync($"frames resuming after the last seek ({env})");
            Assert.True(session.Position >= last - Gop, $"({env}) {session}");
            Assert.Equal(0, session.EndedCount);
            Assert.True(session.Failure is null, $"({env}) {session}");

            // No sample from before a seek once its start was reported: in each epoch video starts at that epoch's start.
            var reported = starts.ToArray();
            Assert.InRange(reported[^1] - source.StartPosition, last - Gop, last); // nothing landed after the last target
            var video = served.Where(s => s.Sample.Stream == source.Video!.Index).ToArray();
            foreach (var (e, sample) in video.Where(s => s.Epoch >= 1 && s.Epoch <= reported.Length))
                Assert.True(sample.Timestamp >= reported[e - 1],
                    $"epoch {e}: video sample at {sample.Timestamp} before the reported start {reported[e - 1]} ({env})");
            var first = video.Where(s => s.Epoch == reported.Length).Select(s => s.Sample).First();
            Assert.True(first.IsKeyframe && first.Timestamp == reported[^1],
                $"first video sample after the last seek is at {first.Timestamp} (key={first.IsKeyframe}), start {reported[^1]} ({env})");
        }
    }

    /// <param name="pauseAgain">
    /// False: Pause, then Play while the start is held; it must play once the start lands, with no second Play. True:
    /// Pause, Play, Pause; it must end up paused. Together they show Media Foundation keeps the commands and applies the
    /// last one: neither "it drops the held Play" (false would never play) nor "it ignores the commands and carries on
    /// playing" (true would play) fits both.
    /// </param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Commands_held_behind_a_stalled_start_apply_the_last_one_when_it_lands(bool pauseAgain)
    {
        // The M5 acceptance stall: a start (Media Foundation's own re-seek) sat behind a stalled stream, the user paused,
        // then pressed Play, and the player kept reporting Paused. So the app re-issues nothing (a re-issue would override a
        // pause pressed meanwhile); the screen follows the user's intent while the player holds it (PlayIntent). Causal:
        // the commands are issued while the stall holds the start, and only the test's release lets it land.
        var target = TimeSpan.FromSeconds(20);
        foreach (var env in new[] { await PlaybackEnvironment.DetectAsync(), new PlaybackEnvironment(false, false) })
        {
            var file = new StallableSource(SyntheticClips.HevcEac3LongMkv());
            using var source = GuardedOpen.Open(file, env);
            // Each reported start opens an epoch; every sample served is tagged with the epoch it was served in. Set before
            // the session, which chains its own SampleServed after this one.
            var starts = new ConcurrentQueue<TimeSpan>();
            var served = new ConcurrentQueue<(int Epoch, MarqueeSource.ServedSample Sample)>();
            int epoch = 0;
            source.StartReported = t =>
            {
                starts.Enqueue(t);
                Interlocked.Increment(ref epoch);
            };
            source.SampleServed = s => served.Enqueue((Volatile.Read(ref epoch), s));
            using var session = new Session(source);
            await session.PlayAsync();
            await session.PlayingOnAsync($"playback under way ({env})");

            // From here, for the failure messages only: the source's landings, Media Foundation's Starting and Paused
            // requests, and the player's states. How Media Foundation works through the held commands (a resume Starting
            // and a Paused, the two collapsed, a brief Playing between them) depends on how fast it gets to them, so no
            // wait or assertion depends on that order.
            var events = new ConcurrentQueue<string>();
            source.SeekLanded += (_, _, _) => events.Enqueue("landed");
            source.Mss.Starting += (_, e) => events.Enqueue(e.Request.StartPosition is null ? "resume" : "start");
            source.Mss.Paused += (_, _) => events.Enqueue("source paused");
            session.PlaybackSession.PlaybackStateChanged += (s, _) => events.Enqueue($"state {s.PlaybackState}");
            string Trace() => $"events=[{string.Join(", ", events)}] {session}";

            file.Stall();
            try
            {
                int interrupts = file.Interrupts;
                session.PlaybackSession.Position = target;
                await session.UntilAsync(() => file.HoldsTheSeek(interrupts), $"the start held at the stalled source ({env})");
                await session.PauseAsync();
                session.Play();
                if (pauseAgain) session.Pause();
                // Issued while the start was still open: nothing has released the stall, so the seek's read still waits.
                Assert.True(file.HoldsTheSeek(interrupts), $"({env}) {Trace()}");
                Assert.Empty(starts);
            }
            finally
            {
                // Released here on a failure too: a source left stalled holds the seek's deferral open, and disposing the
                // player then hangs instead of the test failing.
                file.Release();
            }

            var start = Assert.Single(await StartsAsync(1, "the held start landing"));
            Assert.InRange(start - source.StartPosition, target - Gop, target);
            if (!pauseAgain)
            {
                // The last command was Play: playback runs on from the landing, with no second Play.
                int frames = session.Frames;
                await session.UntilAsync(
                    () => session.PlaybackSession.PlaybackState == MediaPlaybackState.Playing && session.Frames >= frames + 10,
                    $"playback running after the landing, with no second Play ({env})");
                Assert.True(session.Position >= target - Gop, $"({env}) {Trace()}");
            }
            else
            {
                // The last command was Pause. A seek is the barrier that settles it: Media Foundation runs the commands in
                // order and a seek leaves the play state as it is, so by the time its start is reported the held Pause,
                // Play and Pause have all been applied. Had Media Foundation dropped the last Pause (or ignored the
                // commands), the player would be playing from here on. Waited on at the source (the barrier's start), not
                // on SeekCompleted, which can arrive before it.
                var barrier = TimeSpan.FromSeconds(30);
                session.PlaybackSession.Position = barrier;
                var again = (await StartsAsync(2, "the barrier seek's start"))[1] - source.StartPosition;
                Assert.InRange(again, barrier - Gop, barrier);
                await session.UntilAsync(
                    () => session.PlaybackSession.PlaybackState == MediaPlaybackState.Paused && session.Position >= barrier - Gop,
                    $"paused at the barrier once the held commands were applied, the last of them a Pause ({env})");
                // Still a working player that was paused: one Play now runs it.
                int frames = session.Frames;
                session.Play();
                await session.UntilAsync(
                    () => session.PlaybackSession.PlaybackState == MediaPlaybackState.Playing && session.Frames >= frames + 10,
                    $"playback running after a Play once paused ({env})");
            }

            // No stale sample: in each epoch, video starts with a keyframe at that epoch's reported start, and nothing
            // before it is served.
            var reported = starts.ToArray();
            var video = served.Where(s => s.Sample.Stream == source.Video!.Index).ToArray();
            foreach (var (e, sample) in video.Where(s => s.Epoch >= 1))
                Assert.True(sample.Timestamp >= reported[e - 1],
                    $"epoch {e}: video sample at {sample.Timestamp} before the reported start {reported[e - 1]} ({env})");
            var first = video.Where(s => s.Epoch == reported.Length).Select(s => s.Sample).First();
            Assert.True(first.IsKeyframe && first.Timestamp == reported[^1],
                $"first video sample after the last start is at {first.Timestamp} (key={first.IsKeyframe}), start {reported[^1]} ({env})");
            Assert.Equal(0, session.EndedCount);
            Assert.True(session.Failure is null, $"({env}) {Trace()}");

            // The starts reported so far, once there are at least `count`: a wait on the source, not on the player.
            async Task<TimeSpan[]> StartsAsync(int count, string what)
            {
                await session.UntilAsync(() => starts.Count >= count, $"{what} ({env})");
                return starts.ToArray();
            }
        }
    }

    [FfmpegFact]
    public async Task Audio_only_seek_lands_within_1s()
    {
        // Both routes: compressed to Windows (when the Dolby decoder is present) and decoded to PCM by FFmpeg.
        foreach (var env in new[] { await PlaybackEnvironment.DetectAsync(), new PlaybackEnvironment(false, false) })
        {
            using var source = GuardedOpen.Open(new FileByteSource(SyntheticClips.Eac3OnlyMkv()), env);
            var reported = new TaskCompletionSource<TimeSpan>(TaskCreationOptions.RunContinuationsAsynchronously);
            source.StartReported = t => reported.TrySetResult(t);
            using var session = new Session(source);
            await session.PlayAsync();

            var target = TimeSpan.FromSeconds(4);
            var landed = await session.SeekAsync(target);
            var start = await Guard.ResultAsync(reported.Task, "the start report");

            Assert.True((start - target).Duration() <= TimeSpan.FromSeconds(1), $"reported start {start} for {target} ({env}): {session}");
            Assert.Equal(start - source.StartPosition, landed); // the landing is the reported start, on the 0-based timeline
            int audio = source.AudioSamplesServed;
            await session.UntilAsync(() => source.AudioSamplesServed > audio + 5, "audio after the seek");
            Assert.True(session.Failure is null, session.ToString());
        }
    }

    [FfmpegFact]
    public async Task First_video_sample_after_seek_is_a_keyframe_at_the_reported_start()
    {
        // Both audio routes: with PCM the sample straddling the start is trimmed, so no audio at all is before it.
        foreach (var env in new[] { await PlaybackEnvironment.DetectAsync(), new PlaybackEnvironment(false, false) })
        {
            using var source = GuardedOpen.Open(new FileByteSource(SyntheticClips.HevcEac3LongMkv()), env);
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
            await session.PlayingOnAsync($"playback under way ({env})");

            await session.SeekAsync(TimeSpan.FromSeconds(31.3));
            int audio = source.AudioSamplesServed, video = source.VideoSamplesServed;
            await session.UntilAsync(() => source.AudioSamplesServed > audio + 10 && source.VideoSamplesServed > video + 30,
                $"samples after the seek ({env})");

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
        using var source = GuardedOpen.Open(new FileByteSource(SyntheticClips.HevcAacTs()), env);
        Assert.InRange(source.StartPosition.TotalSeconds, 1.0, 2.0);
        var reported = new TaskCompletionSource<TimeSpan>(TaskCreationOptions.RunContinuationsAsynchronously);
        source.StartReported = t => reported.TrySetResult(t);
        var served = new ConcurrentQueue<MarqueeSource.ServedSample>();
        source.SampleServed = served.Enqueue;
        using var session = new Session(source);
        await session.PlayAsync();
        // The position is within the media served so far on the 0-based timeline (read in that order: both only grow).
        var position = session.Position;
        Assert.True(position <= session.ServedEnd + TimeSpan.FromSeconds(0.1), $"the timeline does not start at 0: {session}");

        // Seeking while paused, so the position Media Foundation reports at SeekCompleted is not moving on.
        await session.PauseAsync();
        var target = TimeSpan.FromSeconds(4);
        var landed = await session.SeekAsync(target);
        var start = await Guard.ResultAsync(reported.Task, "the start report"); // the keyframe's own timestamp

        // MPEG-TS seeks by timestamp search, not an index, so it may land on the keyframe after the target.
        Assert.InRange(landed, target - Gop, target + Gop);
        Assert.Equal(start - source.StartPosition, landed);
        // Media Foundation took the reported start as it is: its position is the stream time minus the start.
        Assert.True((start - source.StartPosition - session.SeekCompletedPosition).Duration() < TimeSpan.FromMilliseconds(100),
            $"reported {start} (stream time) but the player is at {session.SeekCompletedPosition}: {session}");
        int frames = session.Frames;
        session.Play();
        await session.UntilAsync(() => session.Frames >= frames + 10, "frames after the seek");
        // Exactly, on what Media Foundation was handed: stream time minus the start, and the keyframe the seek starts
        // from at the landing.
        Assert.All(served, s => Assert.Equal(s.Timestamp - source.StartPosition, s.MediaTimestamp));
        Assert.Contains(served, s => s.Stream == source.Video!.Index && s.Timestamp == start && s.IsKeyframe && s.MediaTimestamp == landed);
        Assert.True(session.Failure is null, session.ToString());
    }

    [FfmpegFact]
    public Task Seek_during_an_http_stall_resumes_from_the_new_position() => SeekDuringStallAsync(pausedFirst: false);

    [FfmpegFact]
    public Task Seek_while_paused_during_an_http_stall_plays_on_after_play() => SeekDuringStallAsync(pausedFirst: true);

    /// <summary>
    /// The pump is blocked in a read behind a paused server and Media Foundation has requests pending (starved), then a
    /// seek, optionally while paused (the spec's "repeat while paused and right after a seek"). The seek's new range
    /// request goes out while the server is still paused, and it lands only after the server is released. The requests
    /// from before the seek are answered empty, and playback goes on from the new position on both streams.
    /// </summary>
    private static async Task SeekDuringStallAsync(bool pausedFirst)
    {
        var bytes = File.ReadAllBytes(SyntheticClips.HevcEac3LongMkv());
        long pauseAt = bytes.Length / 20; // about 3 s in: reached while the pump is still filling its queues
        var handler = new FakeHttpHandler(bytes) { PauseAt = pauseAt };
        var rig = NetworkRig.Open(handler, await PlaybackEnvironment.DetectAsync());
        using var source = rig.Source;
        Assert.True(source.Mss.CanSeek);
        // Before the player starts: from here, a waiting request can only be answered by the release or the seek.
        rig.WaitUntilDrainedToThePause();
        var servedLog = new ConcurrentQueue<string>();
        source.SampleServed = s => servedLog.Enqueue($"{s.Stream}:{s.Timestamp.TotalSeconds:0.###}{(s.IsKeyframe ? "K" : "")}");
        // For each start report and landing: whether the server had been released by then.
        var starts = new ConcurrentQueue<bool>();
        var landings = new ConcurrentQueue<bool>();
        source.StartReported = _ => starts.Enqueue(handler.Released);
        source.SeekLanded += (_, _, _) => landings.Enqueue(handler.Released);
        using var session = new Session(source);
        session.Log = servedLog;
        await session.PlayAsync();

        // The stall reaches the player: the media before the pause is used up and Media Foundation has a request waiting.
        await session.UntilAsync(() => handler.PauseWaitsEntered >= 1 && source.IsStarved, $"playback starving behind the paused server: {rig}");
        if (pausedFirst)
        {
            await session.PauseAsync();
            Assert.True(source.IsStarved, $"the requests from before the pause are still waiting: {session}");
        }
        var target = TimeSpan.FromSeconds(40);
        int requests = handler.RequestCount;
        int waits = handler.PauseWaitsEntered;
        var seek = session.SeekAsync(target);

        // The pump is interrupted mid-stall: the demuxer's seek asks for a new range (Matroska reads its cues at the end
        // of the file first) while the server is still paused, and that request waits on the pause.
        await session.UntilAsync(
            () => handler.RangeStarts.Skip(requests).Any(start => start > pauseAt + 64 * 1024) && handler.PauseWaitsEntered > waits,
            $"the seek's new range request waiting on the paused server: {rig}");
        Assert.False(handler.Released);
        Assert.Empty(starts); // it can't land while the server is paused
        Assert.False(seek.IsCompleted, $"the seek completed while the server was paused: {session}");

        handler.Release();
        var landed = await seek;
        Assert.InRange(landed, target - Gop, target);
        Assert.All(starts, released => Assert.True(released));
        Assert.All(landings, released => Assert.True(released));
        if (pausedFirst) session.Play();
        await session.PlayingOnAsync($"playing on after the seek: {rig}");
        Assert.True(session.Position >= target - Gop, session.ToString());
        Assert.Single(starts);
        // The requests Media Foundation had pending during the stall were from before the seek: answered empty (not
        // with the new position's keyframe), and neither stream ended because of it.
        Assert.Contains(session.Logs, l => l.Contains("request from before a seek", StringComparison.Ordinal));
        Assert.Equal(0, session.EndedCount);
        Assert.True(session.Failure is null, session.ToString());
        Assert.IsNotType<SourceState.Failed>(source.SourceState);
    }

    [FfmpegFact]
    public async Task Skips_during_a_stalled_seek_coalesce_into_one_seek_to_the_cumulative_target()
    {
        // → presses (then a held-key burst) while the source is stalled behind the first seek: Media Foundation
        // serialises Starting behind the outstanding deferral. The presses only move the queued target; once the in-flight
        // seek lands, one seek goes to the cumulative target. (Media Foundation happens to collapse queued Position sets
        // itself today; the coalescer doesn't rely on it, and sets one Position instead of one per press.)
        var env = await PlaybackEnvironment.DetectAsync();
        var file = new StallableSource(SyntheticClips.HevcEac3LongMkv());
        using var source = GuardedOpen.Open(file, env);
        var starts = new ConcurrentQueue<TimeSpan>();
        var landings = new ConcurrentQueue<(TimeSpan Target, TimeSpan Actual, TimeSpan Position)>();
        source.StartReported = t => starts.Enqueue(t - source.StartPosition);
        using var session = new Session(source);
        var positions = new ConcurrentQueue<string>();
        session.PlaybackSession.SeekCompleted += (s, _) => positions.Enqueue($"SeekCompleted pos={s.Position.TotalSeconds:0.###}");

        var sets = new ConcurrentQueue<TimeSpan>();
        void SetPosition(TimeSpan target)
        {
            sets.Enqueue(target);
            session.PlaybackSession.Position = target;
        }

        // --- the skip driver under test: MainWindow's, a press on this thread, the queued seek set from the landing ---
        // Its clock never moves: the 100 s landing timeout is a safety net, not part of this test.
        var skips = new SkipCoalescer(new FakeTimeProvider());
        void Press(TimeSpan delta)
        {
            var ps = session.PlaybackSession;
            if (skips.Press(delta, ps.Position, ps.NaturalDuration) is { } target) SetPosition(target);
        }
        source.SeekLanded += (t, a, readTo) =>
        {
            landings.Enqueue((t, a, session.PlaybackSession.Position));
            if (skips.OnLanded(t) is { } next) _ = Task.Run(() => SetPosition(next)); // MainWindow marshals it to the UI thread
        };
        // --- end of the driver ---

        await session.PlayAsync();
        await session.PlayingOnAsync("playback under way");
        file.Stall();
        int interrupts = file.Interrupts;
        var step = TimeSpan.FromSeconds(10);
        Press(step);
        var first = Assert.Single(sets);
        await session.UntilAsync(() => file.Interrupts > interrupts, $"the first seek in flight at the stalled source: [{Describe()}]");
        for (int i = 0; i < 3; i++) Press(step);
        for (int i = 0; i < 10; i++) // a burst like held keys (auto-repeat), netting zero
        {
            Press(step);
            Press(-step);
        }
        var cumulative = first + step * 3;
        Assert.Empty(starts); // still stalled: nothing reported yet
        // While the seek is in flight a press sets no new Position: only the first press did.
        Assert.True(sets.Count == 1, $"{sets.Count} Position sets while the first seek was in flight: [{Describe()}]");
        Assert.Equal<TimeSpan?>(cumulative, skips.Queued);

        file.Release(); // the server is back
        // Settled: the cumulative target landed and the coalescer is idle, so the driver sets nothing more.
        await session.UntilAsync(
            () => landings.Any(l => (cumulative - l.Actual) is var d && d >= -TimeSpan.FromSeconds(0.5) && d <= Gop) && skips.InFlight is null,
            $"a landing within one GOP of {cumulative}: [{Describe()}]");
        Assert.Equal(2, sets.Count); // the first press, then the one queued seek
        Assert.Equal(2, starts.Count); // the in-flight seek and the cumulative one
        var last = landings.Last();
        Assert.True(last.Actual >= cumulative - Gop && last.Actual <= cumulative + TimeSpan.FromSeconds(0.5),
            $"the last landing {last.Actual} is not within one GOP of {cumulative}: [{Describe()}]");
        await session.PlayingOnAsync($"frames after the stall: [{Describe()}]");
        Assert.True(session.Position >= cumulative - Gop, $"[{Describe()}] {session}");
        Assert.True(session.Failure is null, session.ToString());

        string Describe() =>
            $"first {sets.FirstOrDefault()}; starts {string.Join(", ", starts.Select(s => $"{s.TotalSeconds:0.###}"))}; " +
            $"landings {string.Join(", ", landings.Select(l => $"{l.Target.TotalSeconds:0.###}->{l.Actual.TotalSeconds:0.###} pos={l.Position.TotalSeconds:0.###}"))}; " +
            $"{string.Join(", ", positions)}; sets {string.Join(", ", sets.Select(x => $"{x.TotalSeconds:0.###}"))}";
    }

    [FfmpegFact]
    public async Task A_seek_held_behind_the_network_is_retargeted_and_lands_on_the_new_target_only()
    {
        // The bytes from 30 s to 50 s are held for good (no release: the server never answers for them), and Position goes to
        // 40 s, then the seek is retargeted to 13 s. An MP4 with its index up front (faststart): the seek reads nothing but
        // media, so the held read of 40 s's media is all that stands between the first target and a landing, and the one
        // landing can only be the retarget's. It is the session's first seek: a container whose index is read at open can be
        // retargeted before its first seek returns (unlike Matroska, below).
        var first = TimeSpan.FromSeconds(40);
        var second = TimeSpan.FromSeconds(13);
        var env = await PlaybackEnvironment.DetectAsync();
        var file = new StallableSource(SyntheticClips.H264AacLongMp4());
        using var source = GuardedOpen.Open(file, env);
        var starts = new ConcurrentQueue<MarqueeSource.ReportedStart>();
        source.SeekReported = starts.Enqueue;
        var landings = new ConcurrentQueue<(TimeSpan Target, TimeSpan Actual)>();
        source.SeekLanded += (t, a, _) => landings.Enqueue((t, a));
        var failed = new ConcurrentQueue<TimeSpan>();
        source.SeekFailed += failed.Enqueue;
        var starvation = new ConcurrentQueue<bool>();
        source.StarvationChanged += starvation.Enqueue;
        var served = new ConcurrentQueue<MarqueeSource.ServedSample>();
        source.SampleServed = served.Enqueue;
        using var session = new Session(source);
        await session.PlayAsync();
        await session.PlayingOnAsync("playback under way");
        Assert.False(source.TryRetargetSeek(second, expectedFrom: first)); // no seek in flight
        int generation = served.Last().Generation;
        Assert.All(served, s => Assert.Equal(generation, s.Generation));

        file.HoldRangeForever(source, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(50));
        int interrupts = file.Interrupts;
        var completed = session.SeekToAsync(first);
        await session.UntilAsync(() => file.HoldsTheSeekInRange(interrupts), "the first seek's read held in the range");
        Assert.True(source.IsStarved, $"the open Starting deferral counts as starvation: {session}");
        int events = starvation.Count;

        Assert.True(source.TryRetargetSeek(second, expectedFrom: first));

        Assert.True(source.IsStarved); // the same deferral, still open
        Assert.Equal(events, starvation.Count); // no transition: the starvation count did not change
        await completed; // the one deferral completes, with the retarget's start
        var landing = Assert.Single(landings);
        Assert.Equal(second, landing.Target);
        Assert.InRange(landing.Actual, second - Gop, second);
        var start = Assert.Single(starts);
        Assert.Equal((landing.Actual, generation + 2), (start.Start - source.StartPosition, start.Generation));
        Assert.Empty(failed);
        Assert.False(source.TryRetargetSeek(first, expectedFrom: second)); // landed: nothing to retarget

        await session.PlayingOnAsync("playing on from the retargeted landing");
        Assert.DoesNotContain(served, s => s.Generation == generation + 1); // nothing of the first target's generation
        Assert.All(served, s => Assert.True(s.Generation == generation || s.Generation == start.Generation, $"generation {s.Generation}"));
        var firstVideo = served.First(s => s.Stream == source.Video!.Index && s.Generation == start.Generation);
        Assert.True(firstVideo.IsKeyframe && firstVideo.Timestamp == start.Start,
            $"first video sample after the retarget at {firstVideo.Timestamp} (key={firstVideo.IsKeyframe}), start {start.Start}");
        Assert.Equal(1, file.RangeHolds); // only the first seek's read reached the held range; it was never released
        Assert.True(session.Position >= landing.Actual, session.ToString());
        Assert.Equal(0, session.EndedCount);
        Assert.True(session.Failure is null, session.ToString());
    }

    [FfmpegFact]
    public async Task A_retarget_is_refused_while_the_first_matroska_seek_reads_the_index()
    {
        // FFmpeg reads a Matroska file's Cues (the seek index, at the tail) on the first seek, and interrupting that read can
        // lose the index for the session. With the tail held, the first seek waits in that read: a retarget must refuse,
        // with no interrupt and no new generation, so the caller queues instead.
        var first = TimeSpan.FromSeconds(40);
        var env = await PlaybackEnvironment.DetectAsync();
        var file = new StallableSource(SyntheticClips.HevcEac3LongMkv());
        using var source = GuardedOpen.Open(file, env);
        var landings = new ConcurrentQueue<(TimeSpan Target, TimeSpan Actual)>();
        source.SeekLanded += (t, a, _) => landings.Enqueue((t, a));
        using var session = new Session(source);
        await session.PlayAsync();
        await session.PlayingOnAsync("playback under way");

        file.HoldMatroskaCues();
        int interrupts = file.Interrupts;
        var completed = session.SeekToAsync(first);
        await session.UntilAsync(() => file.HoldsTheSeekInRange(interrupts), "the first seek's Cues read held");
        int generation = source.PumpGeneration;
        int held = file.Interrupts;

        Assert.False(source.TryRetargetSeek(TimeSpan.FromSeconds(13), expectedFrom: first));

        Assert.Equal(held, file.Interrupts); // not interrupted
        Assert.Equal(generation, source.PumpGeneration);
        Assert.True(file.HoldsTheSeekInRange(interrupts), "the Cues read is still waiting");
        Assert.Equal(1, file.RangeHolds);
        Assert.Contains(session.Logs, l => l.Contains("still reading the container's index", StringComparison.Ordinal));
        Assert.Empty(landings);

        // Only to end cleanly: the index read completes, and the seek lands on its own target.
        file.ReleaseHeldRange();
        await completed;
        var landing = Assert.Single(landings);
        Assert.Equal(first, landing.Target);
        Assert.InRange(landing.Actual, first - Gop, first);
        Assert.True(session.Failure is null, session.ToString());
    }

    [FfmpegFact]
    public async Task A_retarget_that_expects_another_seek_is_refused_and_moves_nothing()
    {
        // The open seek was issued with target P (40 s), held behind the network for good. A caller that believes Y (25 s) is in
        // flight (its own seek, still waiting behind P in Media Foundation) asks to move it to Z (13 s): the source refuses, with
        // no interrupt and no new generation, so P is not taken over. The same request with P expected then moves it, and the
        // one landing is Z's: the refusal left the open seek exactly as it was.
        var p = TimeSpan.FromSeconds(40);
        var y = TimeSpan.FromSeconds(25);
        var z = TimeSpan.FromSeconds(13);
        var env = await PlaybackEnvironment.DetectAsync();
        var file = new StallableSource(SyntheticClips.H264AacLongMp4());
        using var source = GuardedOpen.Open(file, env);
        var landings = new ConcurrentQueue<(TimeSpan Target, TimeSpan Actual)>();
        source.SeekLanded += (t, a, _) => landings.Enqueue((t, a));
        using var session = new Session(source);
        await session.PlayAsync();
        await session.PlayingOnAsync("playback under way");

        file.HoldRangeForever(source, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(50));
        int interrupts = file.Interrupts;
        var completed = session.SeekToAsync(p);
        await session.UntilAsync(() => file.HoldsTheSeekInRange(interrupts), "P's read held in the range");
        int generation = source.PumpGeneration;
        int held = file.Interrupts;

        Assert.False(source.TryRetargetSeek(z, expectedFrom: y));

        Assert.Equal(held, file.Interrupts); // not interrupted
        Assert.Equal(generation, source.PumpGeneration); // no new generation
        Assert.True(file.HoldsTheSeekInRange(interrupts), "P's read is still waiting");
        Assert.Empty(landings);
        Assert.Contains(session.Logs, l => l.Contains("was refused: the open seek is to", StringComparison.Ordinal));

        // Expecting P, the same request moves it: the open seek was untouched by the refusal.
        Assert.True(source.TryRetargetSeek(z, expectedFrom: p));
        await completed;
        var landing = Assert.Single(landings);
        Assert.Equal(z, landing.Target);
        Assert.InRange(landing.Actual, z - Gop, z);
        Assert.Equal(1, file.RangeHolds);
        Assert.True(session.Failure is null, session.ToString());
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
        using var source = GuardedOpen.Open(new ThrowingInterruptSource(SyntheticClips.HevcEac3LongMkv()), env);
        // ← / → wired as MainWindow does: a failed start releases the coalescer, so the keys don't wait out its timeout
        // (whose clock never moves here).
        var skips = new SkipCoalescer(new FakeTimeProvider());
        var failed = new ConcurrentQueue<TimeSpan>();
        int landed = 0;
        source.SeekFailed += t =>
        {
            failed.Enqueue(t);
            skips.Release("the seek's start request failed");
        };
        source.SeekFailed += _ => throw new InvalidOperationException("a faulty subscriber must not break the start request");
        source.SeekLanded += (_, _, _) => Interlocked.Increment(ref landed);
        using var session = new Session(source);
        await session.PlayAsync();
        await session.PlayingOnAsync("playback under way");

        var target = skips.Press(TimeSpan.FromSeconds(10), session.Position, session.PlaybackSession.NaturalDuration);
        Assert.NotNull(target);
        await session.SeekToAsync(target.Value); // hangs (and fails the guard) if the deferral is never completed
        Assert.Contains(session.Logs, l => l.Contains("start request failed", StringComparison.Ordinal));
        await session.UntilAsync(() => !failed.IsEmpty, "SeekFailed");
        Assert.Equal(target.Value, Assert.Single(failed));
        Assert.Equal(0, Volatile.Read(ref landed));
        Assert.Null(skips.InFlight); // released: the next press seeks at once
        Assert.NotNull(skips.Press(TimeSpan.FromSeconds(10), session.Position, session.PlaybackSession.NaturalDuration));
        await session.PlayingOnAsync("frames after the failed start request");
        await session.UntilAsync(() => !source.IsStarved, "starvation clearing");
        Assert.True(session.Failure is null, session.ToString());
    }

    [FfmpegFact]
    public async Task A_seek_stuck_behind_a_stalled_source_counts_as_starvation()
    {
        // Media Foundation waits on the Starting deferral during such a seek and asks for no samples: starvation must
        // still be signalled, or the buffering line never appears.
        var env = await PlaybackEnvironment.DetectAsync();
        var file = new StallableSource(SyntheticClips.HevcEac3LongMkv());
        using var source = GuardedOpen.Open(file, env);
        var events = new ConcurrentQueue<bool>();
        source.StarvationChanged += events.Enqueue;
        using var session = new Session(source);
        await session.PlayAsync();
        await session.PlayingOnAsync("playback under way");

        file.Stall();
        int interrupts = file.Interrupts;
        var seek = session.SeekAsync(TimeSpan.FromSeconds(40));

        // The seek has interrupted the stalled source, which happens only after its Starting deferral opened: playback
        // counts as starved, and the seek can't complete while the stall holds.
        await session.UntilAsync(() => file.Interrupts > interrupts, "the seek in flight at the stalled source");
        Assert.True(source.IsStarved, $"events: {string.Join(", ", events)}: {session}");
        Assert.True(events.Last(), $"events: {string.Join(", ", events)}");
        Assert.False(seek.IsCompleted, "the seek completed while the source was stalled");

        file.Release(); // the server is back
        var landed = await seek;
        Assert.InRange(landed, TimeSpan.FromSeconds(38), TimeSpan.FromSeconds(40));
        await session.PlayingOnAsync("frames after the stall");
        await session.UntilAsync(() => !source.IsStarved, "starvation clearing after playback resumed");
        Assert.False(events.Last(), $"events: {string.Join(", ", events)}");
        Assert.True(session.Failure is null, session.ToString());
    }
}
