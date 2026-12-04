using System.Collections.Concurrent;
using Marquee.Core.IO;
using Marquee.Core.Playback;
using Marquee.Core.Tests.Fixtures;
using Marquee.Core.Tests.IO;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace Marquee.Core.Tests.Playback;

/// <summary>
/// M9 characterization of the resync seek (spec A3): a seek half a second away from the position, made through
/// <c>PlaybackSession.Position</c>, is an ordinary seek: Media Foundation sends a Starting with a position (playing or
/// paused), and <see cref="MarqueeSource.SeekLanded"/> carries the clamped target. Like the other seek tests, the target
/// is read from the signal, never from when something ran, and every wait is a condition under the hang guard.
/// </summary>
[Trait("Category", "Playback")]
public class ResyncSeekTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static readonly TimeSpan Half = TimeSpan.FromSeconds(0.5);

    /// <summary>A muted frame-server player on a source, with the landings of its seeks.</summary>
    private sealed class Session : IDisposable
    {
        private readonly MediaPlayer _player;
        private readonly TaskCompletionSource _opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ConcurrentQueue<TimeSpan> _targets = new();
        private readonly ConcurrentQueue<string> _logs = new();
        private string? _failure;

        public Session(MarqueeSource source)
        {
            source.Log += _logs.Enqueue;
            source.SeekLanded += (target, _, _) => _targets.Enqueue(target);
            _player = new MediaPlayer { IsMuted = true, AutoPlay = false, IsVideoFrameServerEnabled = source.Video is not null };
            _player.MediaOpened += (_, _) => _opened.TrySetResult();
            _player.MediaFailed += (_, e) =>
                Volatile.Write(ref _failure, $"{e.Error} 0x{e.ExtendedErrorCode?.HResult ?? 0:X8} {e.ErrorMessage}");
            _player.Source = MediaSource.CreateFromMediaStreamSource(source.Mss);
        }

        public TimeSpan Position => _player.PlaybackSession.Position;
        public MediaPlaybackState State => _player.PlaybackSession.PlaybackState;
        public string? Failure => Volatile.Read(ref _failure);

        /// <summary>The targets of the seeks that landed so far, in order.</summary>
        public TimeSpan[] Targets => _targets.ToArray();

        public Task OpenAsync() => Guard.CompletedAsync(_opened.Task, $"the media opening: {this}");

        public void Play() => _player.Play();

        public async Task PauseAsync()
        {
            _player.Pause();
            await Guard.WaitUntilAsync(() => State == MediaPlaybackState.Paused, $"the player pausing: {this}");
        }

        /// <summary>Sets the position and waits for the next landing; returns its target.</summary>
        public async Task<TimeSpan> SeekAsync(TimeSpan position)
        {
            int before = _targets.Count;
            _player.PlaybackSession.Position = position;
            await Guard.WaitUntilAsync(() => _targets.Count > before || Failure is not null, $"the seek to {position} landing: {this}");
            Assert.True(Failure is null, ToString());
            return _targets.ToArray()[before];
        }

        public override string ToString() =>
            $"state={State} position={Position} failure={Failure ?? "none"} landed targets=[{string.Join(" ", _targets)}] " +
            $"log=[{string.Join(" | ", _logs)}]";

        public void Dispose()
        {
            _player.Pause();
            _player.Source = null;
            _player.Dispose();
        }
    }

    [FfmpegFact]
    public async Task A_seek_half_a_second_back_while_playing_lands()
    {
        var env = await PlaybackEnvironment.DetectAsync();
        using var source = GuardedOpen.Open(new FileByteSource(SyntheticClips.HevcEac3LongMkv()), env);
        using var session = new Session(source);
        try
        {
            await session.OpenAsync();
            session.Play();
            await Guard.WaitUntilAsync(() => session.Position >= TimeSpan.FromSeconds(6) || session.Failure is not null,
                $"playback reaching 6 s: {session}");
            Assert.Equal(MediaPlaybackState.Playing, session.State);

            var requested = session.Position - Half;
            var target = await session.SeekAsync(requested);

            Assert.Equal(source.ClampSeekTarget(requested), target);
            Assert.Equal(requested, target); // inside [0, duration - 1 s]: not moved by the clamp
        }
        finally { output.WriteLine(session.ToString()); }
    }

    /// <summary>The user's seek during a held change: the player is paused.</summary>
    [FfmpegFact]
    public async Task A_seek_half_a_second_back_while_paused_lands()
    {
        var env = await PlaybackEnvironment.DetectAsync();
        using var source = GuardedOpen.Open(new FileByteSource(SyntheticClips.HevcEac3LongMkv()), env);
        using var session = new Session(source);
        try
        {
            await session.OpenAsync();
            session.Play();
            await Guard.WaitUntilAsync(() => session.Position >= TimeSpan.FromSeconds(6) || session.Failure is not null,
                $"playback reaching 6 s: {session}");
            await session.PauseAsync();

            var requested = session.Position - Half;
            var target = await session.SeekAsync(requested);

            Assert.Equal(source.ClampSeekTarget(requested), target);
            Assert.Equal(requested, target);
            Assert.Equal(MediaPlaybackState.Paused, session.State);
        }
        finally { output.WriteLine(session.ToString()); }
    }

    /// <summary>Paused right after open, a seek forward by half a second lands too.</summary>
    [FfmpegFact]
    public async Task A_seek_half_a_second_forward_from_the_start_lands()
    {
        var env = await PlaybackEnvironment.DetectAsync();
        using var source = GuardedOpen.Open(new FileByteSource(SyntheticClips.HevcEac3LongMkv()), env);
        using var session = new Session(source);
        try
        {
            await session.OpenAsync();
            Assert.True(session.Position < Half, session.ToString());

            var requested = session.Position + Half;
            var target = await session.SeekAsync(requested);

            Assert.Equal(source.ClampSeekTarget(requested), target);
            Assert.Equal(requested, target);
        }
        finally { output.WriteLine(session.ToString()); }
    }
}
