using System.Collections.Concurrent;
using Marquee.Core.Audio;
using Marquee.Core.IO;
using Marquee.Core.Playback;
using Marquee.Core.Subtitles;
using Marquee.Core.Tests.Fixtures;
using Marquee.Core.Tests.IO;
using Windows.Media.Core;
using Windows.Media.Playback;
using Xunit.Abstractions;
using AudioTrack = Marquee.Core.Tracks.AudioTrack;

namespace Marquee.Core.Tests.Playback;

/// <summary>
/// Switching the audio track mid-film, end to end through <see cref="MarqueeSource"/> (M3 recipe (b),
/// docs/design/m3-audio-switch-spike.md): the test only sets <c>AudioTracks.SelectedIndex</c> on a real
/// <see cref="MediaPlaybackItem"/>; Media Foundation then sends Starting #1 (an ordinary seek on the old lane),
/// SwitchStreamsRequested, and Starting #2 (the seek that swaps the single audio lane).
/// <para>
/// Samples are told apart by their pump generation, never by when a callback ran: <see cref="MarqueeSource.SampleServed"/>
/// fires after the serve gate is released, so a counter read in it could tag a stale sample as "after the seek". The
/// switching seek's generation comes from <see cref="MarqueeSource.SeekReported"/>. Every wait is a signal or a
/// condition under the hang guard; nothing asserts on time.
/// </para>
/// <para>
/// The tests that act at a playback position pin the end of the media first (<see cref="OpenPinned"/>): playback starves
/// at <see cref="EndPin"/> instead of ending, until the test releases it. A selection or seek made after MediaEnded would
/// wait for Play, so without the pin a slow machine could make a test hang; with it, the media can't end before the action.
/// </para>
/// <see cref="SyntheticClips.MultiLanguageMkv"/>: video 0 (HEVC, keyframes every 2 s); audio 1 rus AC-3 2 ch (default),
/// 2 rus AC-3 6 ch, 3 eng E-AC-3 6 ch, 4 eng AAC 2 ch commentary; 8 s.
/// </summary>
public class AudioSwitchTests(ITestOutputHelper output)
{
    private const int RusSurround = 2, EngSurround = 3;

    /// <summary>
    /// Where a switch is made: past the first keyframe after the start, so the switch seeks back mid-film. Playback reaches
    /// it before the end pin stops it (see <see cref="EndPin"/>).
    /// </summary>
    private static readonly TimeSpan MidFilm = TimeSpan.FromSeconds(2.3);

    /// <summary>
    /// Where <see cref="OpenPinned"/> (and <see cref="TrackOpenTests"/>) pin the end of the 8 s clip.
    /// <list type="bullet">
    /// <item>Past everything the tests read before releasing it: a seek from any position playback can reach lands on the
    /// 4 s keyframe at most, and the last cue starts at 5 s.</item>
    /// <item>Past the pump's read-ahead before playing (its 120-frame video queue: 5 s).</item>
    /// <item>Before the last keyframe (6 s): a Matroska seek that lands on the last indexed keyframe scans on to the end for
    /// a later one, which the pin would hold.</item>
    /// </list>
    /// Media Foundation asks for samples ahead of the position, so playback stops short of the pin: at about 5 s with PCM
    /// audio, and at about 3.6 s with compressed Dolby audio. A test acts at a position below that (<see cref="MidFilm"/>)
    /// or on content (a switch having played on), never at a position playback might not reach.
    /// </summary>
    internal static readonly TimeSpan EndPin = TimeSpan.FromSeconds(5.5);

    /// <summary>The log line of a request on an audio descriptor the lane doesn't play in that request's generation.</summary>
    private const string NotLive = "not the live audio lane";

    /// <summary>The log line of a seek at which Media Foundation's selected audio descriptor isn't the lane's track.</summary>
    private const string SelectionMismatch = "Media Foundation has audio";

    /// <summary>No Dolby decoder: AC-3 and E-AC-3 are decoded to PCM by FFmpeg (the PCM flush path), AAC goes compressed.</summary>
    private static readonly PlaybackEnvironment NoDolby = new(false, false, "en");

    /// <summary>Both audio routes for the switch: PCM to PCM, and whatever this machine does with E-AC-3 and AC-3.</summary>
    private static async Task<PlaybackEnvironment[]> EnvironmentsAsync() =>
        [NoDolby, (await PlaybackEnvironment.DetectAsync()) with { PreferredLanguage = "en" }];

    private static MarqueeSource OpenMultiLanguage(PlaybackEnvironment env, IByteSource? source = null) =>
        GuardedOpen.Open(source ?? new FileByteSource(SyntheticClips.MultiLanguageMkv()), env, s => new PcmDecoder(s));

    /// <summary>
    /// Opens the clip with its end pinned at <see cref="EndPin"/> (<see cref="StallableSource.PinEnd"/>): it can't end
    /// until <see cref="StallableSource.Release"/> (or disposal, which releases).
    /// </summary>
    private static (MarqueeSource Source, StallableSource File) OpenPinned(PlaybackEnvironment env)
    {
        var file = new StallableSource(SyntheticClips.MultiLanguageMkv());
        var source = OpenMultiLanguage(env, file);
        try
        {
            file.PinEnd(source, EndPin);
            return (source, file);
        }
        catch
        {
            source.Dispose();
            throw;
        }
    }

    [Trait("Category", "Playback")]
    [FfmpegFact]
    public async Task Switching_while_playing_swaps_the_lane_in_the_second_seek_and_back_and_plays_to_the_end()
    {
        foreach (var env in await EnvironmentsAsync())
        {
            var (opened, file) = OpenPinned(env);
            using var source = opened;
            Assert.Equal(EngSurround, source.SelectedAudio?.StreamIndex);
            using var session = new SwitchSession(source, output);
            await session.OpenAsync();
            session.Play();
            await session.UntilAsync(() => session.Position >= MidFilm, $"playback under way ({env})");

            session.Select(source.AudioDescriptorIndex(RusSurround));
            await session.SwitchesAsync(1, $"AudioSwitched to Russian ({env})");
            Assert.Equal(RusSurround, session.SwitchedTo[0].StreamIndex);
            Assert.Equal(RusSurround, source.SelectedAudio?.StreamIndex);
            Assert.Equal(RusSurround, source.Audio?.Index);

            // And back, once the Russian track has played on (video and audio served from the switch): the English decoder
            // (PCM without the Dolby decoder) was used before, and is flushed in the swap.
            await session.PlayedOnAfterSwitchAsync($"(to Russian, {env})");
            session.Select(source.AudioDescriptorIndex(EngSurround));
            await session.SwitchesAsync(2, $"AudioSwitched back to English ({env})");
            Assert.Equal(EngSurround, session.SwitchedTo[1].StreamIndex);
            Assert.Equal(EngSurround, source.SelectedAudio?.StreamIndex);

            file.Release(); // the switches are done: let the media end
            await session.EndedAsync($"the media ending after the switches ({env})");
            Assert.True(session.Failure is null, $"({env}) {session}");

            var swaps = session.AssertSwitchSeeks($"({env})", RusSurround, EngSurround);
            int toRussian = swaps[0].Generation, back = swaps[1].Generation;
            var audio = session.Audio;
            // English before the first switching seek, Russian from it, English again from the second: whatever the thread
            // scheduling, because each sample carries the generation it was queued in.
            Assert.Contains(audio, s => s.Generation < toRussian);
            Assert.Contains(audio, s => s.Generation >= toRussian && s.Generation < back);
            Assert.All(audio.Where(s => s.Generation < toRussian), s => Assert.Equal(EngSurround, s.Stream));
            Assert.All(audio.Where(s => s.Generation >= toRussian && s.Generation < back), s => Assert.Equal(RusSurround, s.Stream));
            Assert.All(audio.Where(s => s.Generation >= back), s => Assert.Equal(EngSurround, s.Stream));
            // English to the end of the clip.
            var lastEnd = audio.Where(s => s.Generation >= back).Max(s => s.Timestamp + s.Duration) - source.StartPosition;
            Assert.True(lastEnd >= MarqueeSourceTests.ClipLength - TimeSpan.FromSeconds(0.5),
                $"audio after switching back was served only to {lastEnd} ({env}): {session}");
            if (env == NoDolby)
            {
                // PCM is trimmed exactly at each start.
                foreach (var swap in swaps)
                {
                    var first = audio.First(s => s.Generation == swap.Generation);
                    Assert.True(first.Timestamp >= swap.Start, $"PCM after the switch starts at {first.Timestamp}, before {swap.Start}");
                }
            }
            // At every seek Media Foundation's selected descriptor was the lane's track (Starting #1 the old one, Starting #2
            // the new one). Not asserted here: that no request came on an old descriptor ("not the live audio lane"). Whether
            // one does depends on how Media Foundation's events interleave; it is answered with no sample, which is safe, and
            // the per-generation checks above are the guarantee.
            Assert.DoesNotContain(session.Logs, l => l.Contains(SelectionMismatch, StringComparison.Ordinal));
        }
    }

    [Trait("Category", "Playback")]
    [FfmpegFact]
    public async Task Switching_while_paused_waits_for_play()
    {
        using var source = OpenPinned(NoDolby).Source; // pinned to the end of the test (disposal releases)
        using var session = new SwitchSession(source, output);
        await session.OpenAsync();
        session.Play();
        await session.UntilAsync(() => session.Position >= MidFilm, "playback under way");
        await session.PauseAsync();

        await session.SelectAsync(source.AudioDescriptorIndex(RusSurround));
        // At the list's own signal: Media Foundation holds the switch while paused, and Marquee doesn't force it.
        Assert.False(session.Switched.IsCompleted, session.ToString());
        Assert.Equal(MediaPlaybackState.Paused, session.State);
        Assert.Equal(EngSurround, source.SelectedAudio?.StreamIndex);

        session.Play();
        var switched = await session.ResultAsync(session.Switched, "AudioSwitched after Play");
        Assert.Equal(RusSurround, switched.StreamIndex);
        await session.PlayedOnAfterSwitchAsync("(paused, then Play)");
        var swap = session.AssertSwitchSeeks("(paused, then Play)", RusSurround)[0];
        Assert.All(session.Audio.Where(s => s.Generation >= swap.Generation), s => Assert.Equal(RusSurround, s.Stream));

        // A plain seek after the switch: an ordinary seek, and the new track stays.
        session.SeekTo(TimeSpan.FromSeconds(1));
        await session.UntilAsync(() => session.Reports.Any(r => r.Generation > swap.Generation), "the seek after the switch landing");
        var seek = session.Reports.Single(r => r.Generation > swap.Generation);
        Assert.Null(seek.SwitchedTo);
        await session.UntilAsync(() => session.Audio.Count(s => s.Generation == seek.Generation) >= 10, "audio served after the seek");
        Assert.All(session.Audio.Where(s => s.Generation >= swap.Generation), s => Assert.Equal(RusSurround, s.Stream));
        Assert.Equal(1, session.SwitchRequests);
        Assert.True(session.Failure is null, session.ToString());
    }

    [Trait("Category", "Playback")]
    [FfmpegFact]
    public async Task Switching_during_a_stall_lands_once_the_source_is_back()
    {
        foreach (var env in await EnvironmentsAsync())
        {
            var (opened, file) = OpenPinned(env);
            using var source = opened;
            using var session = new SwitchSession(source, output);
            await session.OpenAsync();
            session.Play();
            await session.UntilAsync(() => session.Position >= MidFilm, $"playback under way ({env})");

            file.Stall();
            int interrupts = file.Interrupts, reports = session.Reports.Length;
            session.Select(source.AudioDescriptorIndex(RusSurround));
            // Starting #1's seek: the pump took it and its own call is held on the stall now (the keyframe is far behind
            // the read position, so FFmpeg must call the source). The pump can't move on, so nothing can land until the release.
            await session.UntilAsync(() => file.HoldsTheSeek(interrupts),
                $"the switch's first seek held on the stalled source ({env})");
            Assert.False(session.Switched.IsCompleted, $"({env}) {session}");
            Assert.Equal(reports, session.Reports.Length); // no seek reported its start
            file.Release(); // the server is back (and the end is free)

            var switched = await session.ResultAsync(session.Switched, $"AudioSwitched after the stall ({env})");
            Assert.Equal(RusSurround, switched.StreamIndex);
            await session.PlayedOnAfterSwitchAsync($"({env}, stalled)");
            var swap = session.AssertSwitchSeeks($"({env}, stalled)", RusSurround)[0];
            Assert.All(session.Audio.Where(s => s.Generation >= swap.Generation), s => Assert.Equal(RusSurround, s.Stream));
            Assert.True(session.Failure is null, $"({env}) {session}");
        }
    }

    [Trait("Category", "Playback")]
    [FfmpegFact]
    public async Task Subtitle_tracks_stay_active_across_a_switch()
    {
        var (opened, file) = OpenPinned(NoDolby);
        using var source = opened;
        var decoded = new ConcurrentQueue<MarqueeSource.DecodedCue>();
        source.SubtitleCueDecoded = decoded.Enqueue;
        var raised = new ConcurrentQueue<SubtitleCue>();
        source.SubtitleCueReady += raised.Enqueue;
        using var session = new SwitchSession(source, output);
        await session.OpenAsync();
        session.Play();
        await session.UntilAsync(() => session.Position >= MidFilm, "playback under way");
        await session.PauseAsync();
        await session.SelectAsync(source.AudioDescriptorIndex(RusSurround));
        session.Play();
        await session.ResultAsync(session.Switched, "AudioSwitched after Play");
        await session.PlayedOnAfterSwitchAsync("(subtitles)");
        var swap = session.AssertSwitchSeeks("(subtitles)", RusSurround)[0];

        // Wherever the switch landed: a seek to 0 after it (a later generation, which keeps the swap's active streams) reads
        // every cue of every text track again. Were the subtitles turned off by the swap, none would be read.
        session.SeekTo(TimeSpan.Zero);
        session.Play(); // a no-op while playing; were the player paused at the end, it would hold the seek until Play
        int[] subtitleStreams = [5, 6, 7, 8];
        await session.UntilAsync(
            () => subtitleStreams.All(stream => decoded.Count(d => d.Generation > swap.Generation && d.Cue.StreamIndex == stream) >= 3),
            $"every subtitle cue read again after the seek to 0 that followed the switch: decoded=[{string.Join(" ", decoded)}]");
        file.Release(); // let the media end
        await session.EndedAsync("the media ending after the switch");
        Assert.True(session.Failure is null, session.ToString());
        Assert.Single(session.SwitchedTo); // the seek to 0 was an ordinary seek: the Russian track stays

        Assert.Equal(12, raised.Count);            // each cue once, the ones read again after the switch dropped
        Assert.Equal(12, raised.Distinct().Count());
    }

    [FfmpegFact]
    public void Selecting_an_unknown_or_unplayable_stream_throws_and_the_current_one_is_a_no_op()
    {
        using var source = OpenMultiLanguage(NoDolby);
        Assert.Throws<ArgumentException>(() => source.SelectAudioForNextSeek(999));
        Assert.Throws<ArgumentException>(() => source.SelectAudioForNextSeek(source.Video!.Index));
        source.SelectAudioForNextSeek(EngSurround); // the current track
        Assert.Equal(EngSurround, source.SelectedAudio?.StreamIndex);
    }

    [Trait("Category", "Playback")]
    [FfmpegFact]
    public async Task The_ranked_pick_is_selected_without_a_switch()
    {
        using var source = OpenMultiLanguage(NoDolby);
        using var session = new SwitchSession(source, output);
        await session.OpenAsync();
        Assert.Equal(4, session.Item.AudioTracks.Count);
        Assert.Equal(0, session.Item.AudioTracks.SelectedIndex);
        Assert.Equal(0, session.SwitchRequests);
        // AudioTracks lists the descriptors in the order they were added (ranked), named as the descriptors are.
        foreach (var track in source.Tracks.Audio)
            Assert.Equal($"audio {track.StreamIndex}", session.Item.AudioTracks[source.AudioDescriptorIndex(track.StreamIndex)].Name);

        session.Play();
        await session.UntilAsync(() => source.AudioSamplesServed > 20, "audio served");
        Assert.Equal(0, session.SwitchRequests);
        Assert.False(session.Switched.IsCompleted, session.ToString());
        Assert.All(session.Audio, s => Assert.Equal(EngSurround, s.Stream));
        Assert.DoesNotContain(session.Logs, l => l.Contains(NotLive, StringComparison.Ordinal)); // no other descriptor was asked
    }

    /// <summary>A muted frame-server player on a <see cref="MediaPlaybackItem"/> of the source, with what the tests check.</summary>
    private sealed class SwitchSession : IDisposable
    {
        private readonly MarqueeSource _source;
        private readonly MediaPlayer _player;
        private readonly TaskCompletionSource<bool> _opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<bool> _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<AudioTrack> _switched = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ConcurrentQueue<AudioTrack> _switches = new();
        private readonly ConcurrentQueue<MarqueeSource.ServedSample> _served = new();
        private readonly ConcurrentQueue<MarqueeSource.ReportedStart> _reports = new();
        private readonly ConcurrentQueue<string> _logs = new();
        private string? _failure;
        private int _selectedIndexChanges, _switchRequests;

        private readonly ITestOutputHelper _output;

        public SwitchSession(MarqueeSource source, ITestOutputHelper output)
        {
            _source = source;
            _output = output;
            source.Log += _logs.Enqueue;
            source.SampleServed = _served.Enqueue;
            source.SeekReported = _reports.Enqueue;
            source.AudioSwitched += t =>
            {
                _switches.Enqueue(t);
                _switched.TrySetResult(t);
            };
            source.Mss.SwitchStreamsRequested += (_, _) => Interlocked.Increment(ref _switchRequests);

            Item = new MediaPlaybackItem(MediaSource.CreateFromMediaStreamSource(source.Mss));
            Item.AudioTracks.SelectedIndexChanged += (_, _) => Interlocked.Increment(ref _selectedIndexChanges);
            _player = new MediaPlayer { IsMuted = true, AutoPlay = false, IsVideoFrameServerEnabled = true };
            _player.MediaOpened += (_, _) => _opened.TrySetResult(true);
            _player.MediaEnded += (_, _) => _ended.TrySetResult(true);
            _player.MediaFailed += (_, e) =>
            {
                Volatile.Write(ref _failure, $"{e.Error} 0x{e.ExtendedErrorCode?.HResult ?? 0:X8} {e.ErrorMessage}");
                _ended.TrySetResult(true);
            };
        }

        public MediaPlaybackItem Item { get; }
        /// <summary>The first AudioSwitched.</summary>
        public Task<AudioTrack> Switched => _switched.Task;

        /// <summary>Every AudioSwitched so far, in order.</summary>
        public AudioTrack[] SwitchedTo => _switches.ToArray();

        public MarqueeSource.ReportedStart[] Reports => _reports.ToArray();
        public IReadOnlyCollection<string> Logs => _logs;
        public string? Failure => Volatile.Read(ref _failure);
        public int SwitchRequests => Volatile.Read(ref _switchRequests);
        public MediaPlaybackState State => _player.PlaybackSession.PlaybackState;
        public TimeSpan Position => _player.PlaybackSession.Position;

        /// <summary>The audio samples served so far, in the order they were handed over.</summary>
        public MarqueeSource.ServedSample[] Audio => _served.Where(s => s.Stream != _source.Video!.Index).ToArray();

        public async Task OpenAsync()
        {
            _player.Source = Item;
            await ResultAsync(_opened.Task, "the media opening");
        }

        public void Play() => _player.Play();

        public void SeekTo(TimeSpan position) => _player.PlaybackSession.Position = position;

        /// <summary>Waits until <paramref name="count"/> AudioSwitched events have been raised.</summary>
        public Task SwitchesAsync(int count, string what) => UntilAsync(() => _switches.Count >= count, what);

        public async Task PauseAsync()
        {
            _player.Pause();
            await UntilAsync(() => State == MediaPlaybackState.Paused, "the player pausing");
        }

        public void Select(int index)
        {
            _logs.Enqueue($"test: AudioTracks.SelectedIndex = {index} at {Position}");
            Item.AudioTracks.SelectedIndex = index;
        }

        /// <summary>Selects, then waits for the track list's SelectedIndexChanged.</summary>
        public async Task SelectAsync(int index)
        {
            int changes = Volatile.Read(ref _selectedIndexChanges);
            Select(index);
            await UntilAsync(() => Volatile.Read(ref _selectedIndexChanges) > changes, "SelectedIndexChanged");
        }

        public Task EndedAsync(string what) => ResultAsync(_ended.Task, what);

        /// <summary>
        /// Awaits <paramref name="task"/> under the hang guard. The failure message shows the session as it is when the
        /// guard runs out (formatted then, not when the wait starts).
        /// </summary>
        public async Task<T> ResultAsync<T>(Task<T> task, string what)
        {
            if (await Task.WhenAny(task, Task.Delay(Guard.HangGuard)).ConfigureAwait(false) != task) Assert.Fail($"hung: {what}: {this}");
            return await task.ConfigureAwait(false);
        }

        /// <summary>Waits until the switching seek's generation has video and 10 audio samples served.</summary>
        public Task PlayedOnAfterSwitchAsync(string context)
        {
            int generation = _reports.Single(r => r.SwitchedTo is not null).Generation;
            return UntilAsync(
                () => _served.Any(s => s.Stream == _source.Video!.Index && s.Generation == generation) &&
                      Audio.Count(s => s.Generation >= generation) >= 10,
                $"video and audio served after the switch {context}");
        }

        /// <summary>
        /// The seeks that applied switches, checked: they switched to <paramref name="streams"/>, in order, and no other seek
        /// switched; each followed an ordinary seek (Starting #1) in the generation before, which landed on the same start
        /// (both Startings carry the same position); its first video sample is a keyframe at its start; and its audio does
        /// not end at or before the start (it was dropped or trimmed).
        /// </summary>
        public MarqueeSource.ReportedStart[] AssertSwitchSeeks(string context, params int[] streams)
        {
            var reports = Reports;
            var swaps = reports.Where(r => r.SwitchedTo is not null).ToArray();
            Assert.Equal(streams, swaps.Select(r => r.SwitchedTo!.StreamIndex).ToArray());
            foreach (var swap in swaps)
            {
                var before = reports.Where(r => r.Generation == swap.Generation - 1).ToArray();
                Assert.True(before.Length == 1 && before[0].SwitchedTo is null && before[0].Start == swap.Start,
                    $"{context} the switch's seek in generation {swap.Generation} did not follow Starting #1 at the same start: {this}");
                var video = _served.Where(s => s.Stream == _source.Video!.Index && s.Generation == swap.Generation).ToArray();
                Assert.NotEmpty(video);
                Assert.True(video[0].IsKeyframe && video[0].Timestamp == swap.Start,
                    $"{context} first video sample after the switch at {video[0].Timestamp} (key={video[0].IsKeyframe}), start {swap.Start}: {this}");
                Assert.All(Audio.Where(s => s.Generation == swap.Generation), s => Assert.True(s.Timestamp + s.Duration > swap.Start,
                    $"{context} audio at {s.Timestamp} ending before the start {swap.Start} was served"));
            }
            return swaps;
        }

        /// <summary>A condition wait under the hang guard; the failure message shows the session as it was then.</summary>
        public async Task UntilAsync(Func<bool> condition, string what)
        {
            var deadline = DateTime.UtcNow + Guard.HangGuard;
            while (!condition())
            {
                if (Failure is not null) Assert.Fail($"MediaFailed while waiting for {what}: {this}");
                if (DateTime.UtcNow >= deadline) Assert.Fail($"hung: {what}: {this}");
                await Task.Delay(10);
            }
        }

        public override string ToString() =>
            $"state={State} position={_player.PlaybackSession.Position} selected={Item.AudioTracks.SelectedIndex} " +
            $"switch requests={SwitchRequests} switched to=[{string.Join(" ", _switches.Select(t => t.StreamIndex))}] " +
            $"failure={Failure ?? "none"} reports=[{string.Join(" ", _reports)}] " +
            $"audio by stream/generation=[{string.Join(" ", Audio.GroupBy(s => (s.Stream, s.Generation)).Select(g => $"{g.Key.Stream}/{g.Key.Generation}:{g.Count()}"))}] " +
            $"log=[{string.Join(" | ", _logs)}]";

        public void Dispose()
        {
            _output.WriteLine(ToString()); // the timeline, for the record
            _player.Pause();
            _player.Source = null;
            _player.Dispose();
        }
    }
}
