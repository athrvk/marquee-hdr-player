using System.Collections.Concurrent;
using Marquee.Core.IO;
using Marquee.Core.Playback;
using Marquee.Core.Tests.Fixtures;
using Marquee.Core.Tests.IO;

namespace Marquee.Core.Tests.Playback;

/// <summary>
/// The production network chain end to end: ResilientHttpSource → ReadAheadSource → AVIO → MediaDemuxer → PacketPump →
/// MarqueeSource → MediaPlayer, against a fake HTTP server that serves a clip's bytes with Range support. The server's
/// pauses hold until the test releases them, and the HTTP source's clock moves only when the test fires a stall
/// (<see cref="NetworkRig"/>): every outcome follows from the order of events, never from how fast the machine is.
/// </summary>
[Trait("Category", "Playback")]
public class HttpPlaybackTests
{
    [FfmpegFact]
    public async Task Plays_hevc_eac3_over_http_with_a_mid_stream_stall()
    {
        var bytes = File.ReadAllBytes(SyntheticClips.HevcEac3Mkv());
        long pauseAt = bytes.Length * 4L / 10;
        var handler = new FakeHttpHandler(bytes) { PauseAt = pauseAt };
        var rig = NetworkRig.Open(handler, await PlaybackEnvironment.DetectAsync());
        using var source = rig.Source;

        var result = await MarqueeSourceTests.PlayAsync(source, whilePlaying: _ => Task.Run(() =>
        {
            // Two stall timeouts during the outage: the body read, then the reissued request's headers.
            rig.FireStall(pauseWait: 1);
            rig.FireStall(pauseWait: 2);
            Guard.WaitUntil(() => handler.PauseWaitsEntered == 3, $"the second reissue waiting on the server: {rig}");
            handler.Release();
        }));

        MarqueeSourceTests.AssertPlayedToEnd(source, result);
        Assert.Collection(
            rig.States,
            s => Assert.Equal(1, Assert.IsType<SourceState.Retrying>(s).Attempt),
            s => Assert.Equal(2, Assert.IsType<SourceState.Retrying>(s).Attempt),
            s => Assert.IsType<SourceState.Streaming>(s));
        // Both reissues asked for exactly where the body stopped.
        Assert.Equal(2, handler.RangeStarts.Count(start => start == pauseAt));
    }

    [FfmpegFact]
    public async Task Server_that_dies_mid_stream_ends_with_source_failed()
    {
        var bytes = File.ReadAllBytes(SyntheticClips.HevcEac3Mkv());
        var handler = new FakeHttpHandler(bytes) { DieAt = bytes.Length * 4L / 10 };
        var rig = NetworkRig.Open(handler, new PlaybackEnvironment(false, false), NetworkRig.WithBackoff);
        using var source = rig.Source;

        var result = await MarqueeSourceTests.PlayAsync(source, whilePlaying: _ => Task.Run(rig.GiveUp));

        string trace = $"{result} {rig}";
        Assert.True(result.Failure is null, $"MediaFailed: {trace}");
        Assert.True(result.Ended, $"playback did not end: {trace}");
        Assert.Contains(result.Logs, l => l.Contains("source failed", StringComparison.Ordinal));
        Assert.Contains(result.Logs, l => l.Contains("gave up", StringComparison.Ordinal));
        Assert.IsType<SourceState.Failed>(rig.States[^1]);
        await Guard.CompletedAsync(source.PumpExited, "the pump thread stopping"); // nothing hangs
    }

    /// <summary>Starvation transitions, each with whether the server's pause had been released when it was raised.</summary>
    private static ConcurrentQueue<(bool Starved, bool Released)> RecordStarvation(MarqueeSource source, FakeHttpHandler handler)
    {
        var events = new ConcurrentQueue<(bool, bool)>();
        source.StarvationChanged += s => events.Enqueue((s, handler.Released));
        return events;
    }

    [FfmpegFact]
    public async Task Starvation_is_signalled_when_a_stall_drains_playback()
    {
        var bytes = File.ReadAllBytes(SyntheticClips.HevcEac3Mkv());
        // Early: the media before the pause runs out while the server is still paused, which it is until released.
        var handler = new FakeHttpHandler(bytes) { PauseAt = bytes.Length / 10 };
        var rig = NetworkRig.Open(handler, await PlaybackEnvironment.DetectAsync());
        using var source = rig.Source;
        // Before the player starts: from here, starvation can only come from the stall draining playback.
        rig.WaitUntilDrainedToThePause();
        var events = RecordStarvation(source, handler);

        var result = await MarqueeSourceTests.PlayAsync(source, whilePlaying: async _ =>
        {
            // Playback runs dry on the media before the pause: starvation is raised while the pause still holds.
            await Guard.WaitUntilAsync(
                () => handler.PauseWaitsEntered >= 1 && source.IsStarved && events.Any(e => e.Starved && !e.Released),
                $"starvation while the server is paused: {rig}");
            handler.Release();
        });

        MarqueeSourceTests.AssertPlayedToEnd(source, result);
        var seen = events.ToArray();
        string trace = $"events: [{string.Join(", ", seen.Select(e => $"{e.Starved}{(e.Released ? "" : " (held)")}"))}] {result} {rig}";
        Assert.False(seen[^1].Starved, $"starvation never cleared: {trace}");
        Assert.Contains(seen, e => !e.Starved && e.Released); // cleared once the data came back
        Assert.False(source.IsStarved);
    }

    [FfmpegFact]
    public async Task A_short_stall_covered_by_buffered_data_never_starves()
    {
        // The rule under test: a stalled, Retrying source does not starve playback while the pump still has data, so the
        // buffering line (1 s of real starvation) never shows for it. Made causal: the pump drains the bytes before the
        // pause into its queues before the player starts, so how much is buffered is fixed by the bytes alone; a stall
        // timeout then puts the source into Retrying, and the pause holds until a second of media has been served.
        var bytes = File.ReadAllBytes(SyntheticClips.HevcEac3Mkv());
        var handler = new FakeHttpHandler(bytes) { PauseAt = bytes.Length * 4L / 10 };
        var rig = NetworkRig.Open(handler, await PlaybackEnvironment.DetectAsync());
        using var source = rig.Source;
        rig.WaitUntilDrainedToThePause();
        rig.FireStall(pauseWait: 1);
        Guard.WaitUntil(() => handler.PauseWaitsEntered == 2, $"the reissue waiting on the server: {rig}");
        Assert.IsType<SourceState.Retrying>(source.SourceState);

        // One second of media on each stream, and a margin below what is queued (asserted, not assumed).
        const int video = 24, audio = 32, margin = 10;
        int videoQueued = source.QueuedSamples(source.Video!.Index), audioQueued = source.QueuedSamples(source.Audio!.Index);
        Assert.True(videoQueued >= video + margin && audioQueued >= audio + margin,
            $"too little queued before the pause: video {videoQueued}, audio {audioQueued}: {rig}");

        // Each starvation event with how much of each stream had been served when it was raised.
        var events = new ConcurrentQueue<(bool Starved, int Video, int Audio, bool Released)>();
        source.StarvationChanged += s => events.Enqueue((s, source.VideoSamplesServed, source.AudioSamplesServed, handler.Released));

        var result = await MarqueeSourceTests.PlayAsync(source, whilePlaying: async _ =>
        {
            await Guard.WaitUntilAsync(
                () => source.VideoSamplesServed >= video && source.AudioSamplesServed >= audio,
                $"a second of media served from the queues while the source retries: {rig}");
            Assert.IsType<SourceState.Retrying>(source.SourceState);
            handler.Release();
        });

        MarqueeSourceTests.AssertPlayedToEnd(source, result);
        string trace = $"events: [{string.Join(", ", events.Select(e => $"{e.Starved}@v{e.Video}/a{e.Audio}{(e.Released ? "" : " (held)")}"))}] {result} {rig}";
        // Starvation raised while both streams were still under a second served. Both queues were asserted to hold more
        // than that, so no queue was empty then: only a starvation not caused by an empty queue (one driven by the
        // Retrying state, say) can trip this. That is the "Retrying alone never starves" rule at the MarqueeSource level.
        // It is "and", not "or": the player can run one stream ahead of the other (audio preroll), so a stream that
        // really did run dry while the other was under a second is not a failure. The line's own 1 s rule is covered,
        // on a fake clock, by PlaybackStatusTests (Starvation_for_1s_shows_..., Source_retrying_alone_never_shows_the_line).
        Assert.DoesNotContain(events, e => e.Starved && e.Video < video && e.Audio < audio);
        Assert.Collection(
            rig.States,
            s => Assert.IsType<SourceState.Retrying>(s),
            s => Assert.IsType<SourceState.Streaming>(s));
        Assert.True(handler.Released, trace);
    }
}
