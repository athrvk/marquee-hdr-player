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
    private static readonly Uri Url = new("http://example.test/clip.mkv");
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

    private static readonly ResilienceOptions Options = new(
        StallTimeout: TimeSpan.FromMilliseconds(500),
        Backoff: [TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(200)],
        GiveUpAfter: TimeSpan.FromSeconds(2),
        ReadAheadBytes: 128 * 1024);

    /// <summary>The production chain over a fake server; health is observed only through the MarqueeSource events.</summary>
    private static MarqueeSource OpenOverHttp(FakeHttpHandler handler, PlaybackEnvironment env) =>
        MarqueeSource.Open(
            new ReadAheadSource(new ResilientHttpSource(Url, Options, handler), Options.ReadAheadBytes), env);

    private static DemuxPacket Packet(int n) =>
        new(0, new byte[16], TimeSpan.FromMilliseconds(n), null, TimeSpan.Zero, true);

    [FfmpegFact]
    public async Task Ended_reports_EndOfMedia_at_eof()
    {
        var env = await PlaybackEnvironment.DetectAsync();
        using var source = MarqueeSource.Open(new FileByteSource(SyntheticClips.HevcEac3Mkv()), env);
        var ended = new ConcurrentQueue<(EndReason Reason, string? Detail)>();
        source.Ended += (r, d) => ended.Enqueue((r, d));

        var result = await MarqueeSourceTests.PlayAsync(source, MarqueeSourceTests.EndTimeout);

        MarqueeSourceTests.AssertPlayedToEnd(source, result);
        // A seekable source parks at the end (the user may seek back), so the pump is still there until Dispose.
        Assert.False(source.PumpExited.IsCompleted, "the pump exited at the end of a seekable source");
        var single = Assert.Single(ended);
        Assert.Equal(EndReason.EndOfMedia, single.Reason);
        Assert.Null(single.Detail);
        Assert.Equal(EndReason.EndOfMedia, source.EndedWith);
        source.Dispose();
        await source.PumpExited.WaitAsync(Wait);
        Assert.Single(ended); // disposing afterwards adds nothing
    }

    [FfmpegFact]
    public async Task Ended_reports_SourceFailed_with_reason_when_the_source_dies()
    {
        var bytes = File.ReadAllBytes(SyntheticClips.HevcEac3Mkv());
        var handler = new FakeHttpHandler(bytes) { DieAt = bytes.Length * 4L / 10 };
        using var source = OpenOverHttp(handler, new PlaybackEnvironment(false, false));
        var ended = new ConcurrentQueue<(EndReason Reason, string? Detail)>();
        var states = new ConcurrentQueue<SourceState>();
        source.Ended += (r, d) => ended.Enqueue((r, d));
        source.SourceStateChanged += states.Enqueue;

        var result = await MarqueeSourceTests.PlayAsync(source, MarqueeSourceTests.EndTimeout);

        Assert.True(result.Failure is null, $"MediaFailed: {result}");
        Assert.True(result.Ended, $"playback did not end: {result}");
        await source.PumpExited.WaitAsync(Wait);
        var single = Assert.Single(ended);
        Assert.Equal(EndReason.SourceFailed, single.Reason);
        Assert.Contains("gave up", single.Detail, StringComparison.Ordinal);
        Assert.Equal(EndReason.SourceFailed, source.EndedWith);
        Assert.IsType<SourceState.Failed>(states.Last());
        Assert.IsType<SourceState.Failed>(source.SourceState);
    }

    [FfmpegFact]
    public async Task SourceStateChanged_forwards_Retrying_and_Streaming_through_ReadAhead()
    {
        var bytes = File.ReadAllBytes(SyntheticClips.HevcEac3Mkv());
        // Early and longer than the media queued ahead of it: playback runs dry during the outage.
        var handler = new FakeHttpHandler(bytes) { PauseAt = bytes.Length / 10, PauseFor = TimeSpan.FromSeconds(1.8) };
        var env = await PlaybackEnvironment.DetectAsync();
        using var source = OpenOverHttp(handler, env);
        var states = new ConcurrentQueue<SourceState>();
        source.SourceStateChanged += states.Enqueue;

        var result = await MarqueeSourceTests.PlayAsync(source, MarqueeSourceTests.EndTimeout);

        MarqueeSourceTests.AssertPlayedToEnd(source, result);
        var seen = states.ToArray();
        string trace = $"states: [{string.Join(", ", seen)}] {result}";
        int firstRetry = Array.FindIndex(seen, s => s is SourceState.Retrying);
        Assert.True(firstRetry >= 0, $"no Retrying forwarded: {trace}");
        Assert.True(seen.Skip(firstRetry + 1).Any(s => s is SourceState.Streaming), $"no Streaming after Retrying: {trace}");
        Assert.DoesNotContain(seen, s => s is SourceState.Failed);
        Assert.IsType<SourceState.Streaming>(source.SourceState);
        // Playback ran dry: the 8 s clip took clearly longer than 8 s because of the outage.
        Assert.True(result.Elapsed >= TimeSpan.FromSeconds(8.5), $"playback was never starved: {trace}");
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
        await pump.Exited.WaitAsync(Wait);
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
        await pump.Exited.WaitAsync(Wait);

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
        await pump.Exited.WaitAsync(Wait); // onExit and Exited still happen
        pump.Dispose();
    }
}
