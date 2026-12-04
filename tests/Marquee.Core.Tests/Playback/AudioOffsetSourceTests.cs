using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;
using Marquee.Core.IO;
using Marquee.Core.Playback;
using Marquee.Core.Sync;
using Marquee.Core.Tests.Fixtures;
using Marquee.Core.Tests.IO;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace Marquee.Core.Tests.Playback;

/// <summary>
/// M9 (spec A3): the audio offset through a real <see cref="MarqueeSource"/>. The stored offset goes into the pump at open
/// (wanted and in effect, with the open cut at the start position), an audio-only item refuses one, and the served samples
/// and the <c>sync: generation</c> log line prove the shift: served minus stream time is the offset.
/// </summary>
public partial class AudioOffsetSourceTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static readonly TimeSpan Minus150 = TimeSpan.FromMilliseconds(-150);
    private static readonly TimeSpan Plus100 = TimeSpan.FromMilliseconds(100);

    /// <summary>No Dolby decoder: E-AC-3 is decoded to PCM by FFmpeg, so the PCM trim runs at the open cut and after a seek.</summary>
    private static readonly PlaybackEnvironment NoDolby = new(false, false, "en");

    [FfmpegFact]
    public async Task A_source_opened_with_an_offset_queues_shifted_audio()
    {
        var env = await PlaybackEnvironment.DetectAsync();
        using var source = GuardedOpen.Open(new FileByteSource(SyntheticClips.H264AacLongMp4()), env, null, Minus150);

        Assert.True(source.CanSyncAudio);
        Assert.Equal((Minus150, Minus150), (source.AudioOffsetWanted, source.AudioOffsetInEffect));
        var audio = new List<PumpSample>();
        for (int i = 0; i < 60; i++)
            audio.Add(await Guard.ResultAsync(source.TakeQueuedAsync(source.Audio!.Index), "an audio sample") ?? throw new InvalidOperationException("audio ended"));

        Assert.All(audio, s => Assert.Equal(s.StreamTimestamp!.Value + Minus150, s.Timestamp));
        Assert.All(audio, s => Assert.True(s.Timestamp >= source.StartPosition, $"audio at {s.Timestamp}, before the start {source.StartPosition}"));
        var video = await Guard.ResultAsync(source.TakeQueuedAsync(source.Video!.Index), "a video sample");
        Assert.Null(video!.StreamTimestamp); // video is never shifted
    }

    [FfmpegFact]
    public async Task An_audio_only_source_refuses_an_offset()
    {
        var env = await PlaybackEnvironment.DetectAsync();
        using var source = GuardedOpen.Open(new FileByteSource(SyntheticClips.Eac3OnlyMkv()), env, null, Minus150);
        var logs = new ConcurrentQueue<string>();
        source.Log += logs.Enqueue; // after Open, as the app subscribes: the stored offset's line comes as an open note

        Assert.Single(logs, l => l == IgnoredLine);
        Assert.False(source.CanSyncAudio);
        Assert.False(source.SetAudioOffset(Plus100));
        Assert.Single(logs, l => l == IgnoredLine); // once per item
        Assert.Equal((TimeSpan.Zero, TimeSpan.Zero), (source.AudioOffsetWanted, source.AudioOffsetInEffect));
        var sample = await Guard.ResultAsync(source.TakeQueuedAsync(source.Audio!.Index), "an audio sample");
        Assert.Null(sample!.StreamTimestamp);
    }

    private const string IgnoredLine = "audio offset ignored: no video lane";

    [FfmpegFact]
    public async Task An_audio_only_source_logs_its_first_refused_change_once()
    {
        var env = await PlaybackEnvironment.DetectAsync();
        using var source = GuardedOpen.Open(new FileByteSource(SyntheticClips.Eac3OnlyMkv()), env, null, TimeSpan.Zero);
        var logs = new ConcurrentQueue<string>();
        source.Log += logs.Enqueue;
        Assert.DoesNotContain(IgnoredLine, logs); // no stored offset: nothing to note at open

        Assert.False(source.SetAudioOffset(Plus100));
        Assert.Single(logs, l => l == IgnoredLine);
        Assert.False(source.SetAudioOffset(Minus150));
        Assert.Single(logs, l => l == IgnoredLine);
    }

    [GeneratedRegex(@"^sync: generation (\d+): audio offset ([+-]?\d+) ms in effect, first audio sample stream (\S+) served (\S+) \(start (\S+)\)$")]
    private static partial Regex SyncLine();

    /// <summary>A <see cref="SyncText.Clock"/> time back to a <see cref="TimeSpan"/>.</summary>
    private static TimeSpan ParseClock(string text)
    {
        bool negative = text.StartsWith('-');
        var value = TimeSpan.ParseExact(negative ? text[1..] : text, @"h\:mm\:ss\.fff", CultureInfo.InvariantCulture);
        return negative ? -value : value;
    }

    private sealed record SyncLog(int Generation, int OffsetMs, TimeSpan Stream, TimeSpan Served, TimeSpan Start);

    private static SyncLog? FindSyncLine(IEnumerable<string> logs, Func<SyncLog, bool> where)
    {
        foreach (var line in logs)
        {
            var m = SyncLine().Match(line);
            if (!m.Success) continue;
            var entry = new SyncLog(
                int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture),
                ParseClock(m.Groups[3].Value), ParseClock(m.Groups[4].Value), ParseClock(m.Groups[5].Value));
            if (where(entry)) return entry;
        }
        return null;
    }

    [FfmpegFact]
    [Trait("Category", "Playback")]
    public async Task Served_audio_carries_the_offset_and_the_log_says_so()
    {
        var logs = new ConcurrentQueue<string>();
        var served = new ConcurrentQueue<MarqueeSource.ServedSample>();
        using var source = GuardedOpen.Open(new FileByteSource(SyntheticClips.HevcEac3LongMkv()), NoDolby, null, Minus150);
        source.Log += logs.Enqueue;
        source.SampleServed = served.Enqueue;
        string? failure = null;
        var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var player = new MediaPlayer { IsMuted = true, AutoPlay = false, IsVideoFrameServerEnabled = true };
        string State() =>
            $"position={player.PlaybackSession.Position} state={player.PlaybackSession.PlaybackState} failure={failure ?? "none"} " +
            $"log=[{string.Join(" | ", logs)}]";
        try
        {
            player.MediaOpened += (_, _) => opened.TrySetResult();
            player.MediaFailed += (_, e) => Volatile.Write(ref failure, $"{e.Error} {e.ErrorMessage}");
            player.Source = MediaSource.CreateFromMediaStreamSource(source.Mss);
            await Guard.CompletedAsync(opened.Task, "the media opening");
            player.Play();

            await Guard.WaitUntilAsync(
                () => player.PlaybackSession.Position >= TimeSpan.FromSeconds(3) || Volatile.Read(ref failure) is not null,
                $"playback reaching 3 s: {State()}");
            Assert.Null(Volatile.Read(ref failure));
            var opening = FindSyncLine(logs, l => l.Generation == 0);
            Assert.True(opening is not null, State());
            Assert.Contains(logs, l => l.StartsWith(
                "sync: generation 0: audio offset -150 ms in effect, first audio sample stream ", StringComparison.Ordinal));
            Assert.Equal(Minus150, opening.Served - opening.Stream); // also on a PCM sample trimmed at the open cut (F1)
            Assert.Equal(TimeSpan.Zero, opening.Start);

            Assert.True(source.SetAudioOffset(Plus100));
            Assert.Equal(Minus150, source.AudioOffsetInEffect); // wanted only, until a seek binds it
            player.PlaybackSession.Position -= TimeSpan.FromSeconds(0.5);
            SyncLog? after = null;
            await Guard.WaitUntilAsync(
                () => (after = FindSyncLine(logs, l => l.Generation > 0 && l.OffsetMs == 100)) is not null
                    || Volatile.Read(ref failure) is not null,
                $"the sync line of the seek's generation: {State()}");
            Assert.Null(Volatile.Read(ref failure));

            Assert.Equal(Plus100, after!.Served - after.Stream);
            Assert.True(after.Served >= after.Start, $"served at {after.Served}, before the start {after.Start}");
            Assert.Equal(Plus100, source.AudioOffsetInEffect);
            var audio = served.Where(s => s.Stream == source.Audio!.Index).ToList();
            Assert.Contains(audio, s => s.Generation == after.Generation);
            Assert.All(audio, s => Assert.Equal(
                s.StreamTimestamp!.Value - source.StartPosition + (s.Generation == 0 ? Minus150 : Plus100), s.MediaTimestamp));
            Assert.All(served.Where(s => s.Stream == source.Video!.Index), s => Assert.Null(s.StreamTimestamp));
        }
        finally
        {
            output.WriteLine(State());
            player.Pause();
            player.Source = null;
            player.Dispose();
        }
    }

    [Fact]
    public void SyncText_formats_offsets_and_clock_times()
    {
        Assert.Equal("-150", SyncText.SignedMs(TimeSpan.FromMilliseconds(-150)));
        Assert.Equal("+150", SyncText.SignedMs(TimeSpan.FromMilliseconds(150)));
        Assert.Equal("0", SyncText.SignedMs(TimeSpan.Zero));
        Assert.Equal("0:12:03.400", SyncText.Clock(new TimeSpan(0, 0, 12, 3, 400)));
        Assert.Equal("1:00:00.000", SyncText.Clock(TimeSpan.FromHours(1)));
        Assert.Equal("-0:00:00.022", SyncText.Clock(TimeSpan.FromTicks(-215_000))); // the millisecond at or below
    }
}
