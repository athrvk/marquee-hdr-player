using System.Collections.Concurrent;
using Marquee.Core.Demux;
using Marquee.Core.IO;
using Marquee.Core.Playback;
using Marquee.Core.Tests.Fixtures;
using Marquee.Core.Tests.IO;

namespace Marquee.Core.Tests.Playback;

/// <summary>Source health (Retrying/Streaming/Failed) and the typed end reason, as exposed by <see cref="MarqueeSource"/>.</summary>
public class MarqueeSourceHealthTests
{
    private static DemuxPacket Packet(int n) =>
        new(0, new byte[16], TimeSpan.FromMilliseconds(n), null, TimeSpan.Zero, true);

    [Trait("Category", "Playback")]
    [FfmpegFact]
    public async Task Ended_reports_EndOfMedia_at_eof()
    {
        var env = await PlaybackEnvironment.DetectAsync();
        using var source = GuardedOpen.Open(new FileByteSource(SyntheticClips.HevcEac3Mkv()), env);
        var ended = new ConcurrentQueue<(EndReason Reason, string? Detail)>();
        source.Ended += (r, d) => ended.Enqueue((r, d));
        // The pump reads ahead from Open, and Ended isn't replayed: a short clip can end before the subscription. Read
        // EndedWith after subscribing, as the app does (the pump records the end before it raises Ended).
        bool endedBeforeSubscribing = source.EndedWith == EndReason.EndOfMedia;

        var result = await MarqueeSourceTests.PlayAsync(source);

        MarqueeSourceTests.AssertPlayedToEnd(source, result);
        // A seekable source parks at the end (the user may seek back), so the pump is still there until Dispose.
        Guard.WaitUntil(() => source.IsPumpIdle || source.PumpExited.IsCompleted, "the pump parking at the end");
        Assert.False(source.PumpExited.IsCompleted, "the pump exited at the end of a seekable source");
        // Exactly one end, whichever way it was seen: the event (at most once, and then EndOfMedia with no detail), or, when
        // it came before the subscription, the recorded end alone.
        Assert.True(ended.Count <= 1, $"one run to the end raised Ended {ended.Count} times");
        if (ended.TryPeek(out var single))
        {
            Assert.Equal(EndReason.EndOfMedia, single.Reason);
            Assert.Null(single.Detail);
        }
        else Assert.True(endedBeforeSubscribing, "no Ended event, and the source had not ended before the subscription");
        Assert.Equal(EndReason.EndOfMedia, source.EndedWith);
        Assert.Null(source.EndDetail);
        int before = ended.Count;
        source.Dispose();
        await Guard.CompletedAsync(source.PumpExited, "the pump thread stopping");
        Assert.Equal(before, ended.Count); // disposing afterwards adds nothing
    }

    [Trait("Category", "Playback")]
    [FfmpegFact]
    public async Task Ended_reports_SourceFailed_with_reason_when_the_source_dies()
    {
        var bytes = File.ReadAllBytes(SyntheticClips.HevcEac3Mkv());
        var handler = new FakeHttpHandler(bytes) { DieAt = bytes.Length * 4L / 10 };
        var rig = NetworkRig.Open(handler, new PlaybackEnvironment(false, false), NetworkRig.WithBackoff);
        using var source = rig.Source;
        var ended = new ConcurrentQueue<(EndReason Reason, string? Detail)>();
        var states = new ConcurrentQueue<SourceState>();
        source.Ended += (r, d) => ended.Enqueue((r, d));
        source.SourceStateChanged += states.Enqueue;

        var result = await MarqueeSourceTests.PlayAsync(source, whilePlaying: _ => Task.Run(rig.GiveUp));

        Assert.True(result.Failure is null, $"MediaFailed: {result} {rig}");
        Assert.True(result.Ended, $"playback did not end: {result} {rig}");
        await Guard.CompletedAsync(source.PumpExited, "the pump thread stopping");
        var single = Assert.Single(ended);
        Assert.Equal(EndReason.SourceFailed, single.Reason);
        Assert.Contains("gave up", single.Detail, StringComparison.Ordinal);
        Assert.Equal(EndReason.SourceFailed, source.EndedWith);
        Assert.IsType<SourceState.Failed>(states.Last());
        Assert.IsType<SourceState.Failed>(source.SourceState);
    }

    [Trait("Category", "Playback")]
    [FfmpegFact]
    public async Task SourceStateChanged_forwards_Retrying_and_Streaming_through_ReadAhead()
    {
        var bytes = File.ReadAllBytes(SyntheticClips.HevcEac3Mkv());
        // Early: the media before the pause runs out while the server is still paused, which it is until released.
        var handler = new FakeHttpHandler(bytes) { PauseAt = bytes.Length / 10 };
        var rig = NetworkRig.Open(handler, await PlaybackEnvironment.DetectAsync());
        using var source = rig.Source;
        // Before the player starts: from here, starvation can only come from the stall draining playback.
        rig.WaitUntilDrainedToThePause();
        var states = new ConcurrentQueue<SourceState>();
        source.SourceStateChanged += states.Enqueue;
        bool starvedWhileRetrying = false;

        var result = await MarqueeSourceTests.PlayAsync(source, whilePlaying: async _ =>
        {
            await Task.Run(() => rig.FireStall(pauseWait: 1));
            Assert.IsType<SourceState.Retrying>(source.SourceState); // forwarded synchronously, before the rig saw it
            // The outage reaches playback: it runs dry while the source retries and the pause still holds.
            await Guard.WaitUntilAsync(() => handler.PauseWaitsEntered == 2 && source.IsStarved, $"playback running dry: {rig}");
            starvedWhileRetrying = source.SourceState is SourceState.Retrying && !handler.Released;
            handler.Release();
        });

        MarqueeSourceTests.AssertPlayedToEnd(source, result);
        string trace = $"states: [{string.Join(", ", states)}] {result} {rig}";
        Assert.True(starvedWhileRetrying, trace);
        Assert.Collection(
            states,
            s => Assert.Equal(1, Assert.IsType<SourceState.Retrying>(s).Attempt),
            s => Assert.IsType<SourceState.Streaming>(s));
        Assert.IsType<SourceState.Streaming>(source.SourceState);
    }

    [Fact]
    public async Task Ended_is_raised_exactly_once_without_seeking()
    {
        int raised = 0;
        EndReason? reason = null;
        int n = 0;
        PacketReader reader = (out DemuxPacket p) =>
        {
            if (n < 3) { p = Packet(n++); return true; }
            p = null!;
            return false;
        };
        var streams = new[] { new PumpStream(0, 10, pk => [PumpSample.From(pk)]) };
        var pump = new PacketPump(reader, streams, onEnded: (r, _) =>
        {
            Interlocked.Increment(ref raised);
            reason = r;
        });
        pump.Start();
        await Guard.CompletedAsync(pump.Exited, "the pump thread stopping");
        pump.Dispose();
        pump.Dispose();

        Assert.Equal(1, Volatile.Read(ref raised));
        Assert.Equal(EndReason.EndOfMedia, reason);
        Assert.Equal(EndReason.EndOfMedia, pump.EndedWith);
    }

    [Fact]
    public async Task Ended_is_not_raised_when_dispose_comes_first()
    {
        int raised = 0;
        using var release = new ManualResetEventSlim();
        PacketReader reader = (out DemuxPacket p) =>
        {
            release.Wait();
            throw new ObjectDisposedException("source"); // what a disposed source does to the blocked read
        };
        var pump = new PacketPump(
            reader, [new PumpStream(0, 10, pk => [PumpSample.From(pk)])], onEnded: (_, _) => Interlocked.Increment(ref raised));
        pump.Start();

        pump.Dispose();
        release.Set();
        await Guard.CompletedAsync(pump.Exited, "the pump thread stopping");

        Assert.Equal(0, Volatile.Read(ref raised));
        Assert.Null(pump.EndedWith);
    }

    [Fact]
    public async Task Throwing_Ended_subscriber_does_not_kill_the_pump()
    {
        PacketReader reader = (out DemuxPacket p) => { p = null!; return false; };
        var pump = new PacketPump(
            reader, [new PumpStream(0, 10, pk => [PumpSample.From(pk)])], onEnded: (_, _) => throw new InvalidOperationException("boom"));
        pump.Start();
        await Guard.CompletedAsync(pump.Exited, "the pump thread stopping"); // onExit and Exited still happen
        pump.Dispose();
    }
}
