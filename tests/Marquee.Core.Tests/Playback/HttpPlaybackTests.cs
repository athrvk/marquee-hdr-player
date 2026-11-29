using System.Collections.Concurrent;
using Marquee.Core.IO;
using Marquee.Core.Playback;
using Marquee.Core.Tests.Fixtures;
using Marquee.Core.Tests.IO;

namespace Marquee.Core.Tests.Playback;

/// <summary>
/// The production network chain end to end: ResilientHttpSource → ReadAheadSource → AVIO → MediaDemuxer → PacketPump →
/// MarqueeSource → MediaPlayer, against a fake HTTP server that serves a clip's bytes with Range support.
/// </summary>
public class HttpPlaybackTests
{
    private static readonly Uri Url = new("http://example.test/clip.mkv");

    /// <summary>
    /// Short timeouts keep the tests fast. A small read-ahead (instead of 64 MB) keeps the read-ahead from swallowing
    /// the whole 1 MB clip while the header is parsed, so the network trouble lands while the pump is reading.
    /// </summary>
    private static readonly ResilienceOptions Options = new(
        StallTimeout: TimeSpan.FromMilliseconds(500),
        Backoff: [TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(200)],
        GiveUpAfter: TimeSpan.FromSeconds(2),
        ReadAheadBytes: 128 * 1024);

    private static MarqueeSource OpenOverHttp(
        FakeHttpHandler handler, PlaybackEnvironment env, ConcurrentQueue<SourceState> states)
    {
        var http = new ResilientHttpSource(Url, Options, handler);
        http.StateChanged += states.Enqueue;
        return MarqueeSource.Open(new ReadAheadSource(http, Options.ReadAheadBytes), env);
    }

    [FfmpegFact]
    public async Task Plays_hevc_eac3_over_http_with_a_mid_stream_stall()
    {
        var bytes = File.ReadAllBytes(SyntheticClips.HevcEac3Mkv());
        long pauseAt = bytes.Length * 4L / 10;
        var handler = new FakeHttpHandler(bytes) { PauseAt = pauseAt, PauseFor = TimeSpan.FromSeconds(1.5) };
        var states = new ConcurrentQueue<SourceState>();
        var env = await PlaybackEnvironment.DetectAsync();
        using var source = OpenOverHttp(handler, env, states);

        var result = await MarqueeSourceTests.PlayAsync(source, MarqueeSourceTests.EndTimeout);

        MarqueeSourceTests.AssertPlayedToEnd(source, result);
        var seen = states.ToArray();
        string trace = $"states: [{string.Join(", ", seen)}] range starts: [{string.Join(", ", handler.RangeStarts)}]";
        int firstRetry = Array.FindIndex(seen, s => s is SourceState.Retrying);
        Assert.True(firstRetry >= 0, $"no Retrying state: {trace}");
        Assert.True(seen.Skip(firstRetry + 1).Any(s => s is SourceState.Streaming), $"no Streaming after Retrying: {trace}");
        Assert.DoesNotContain(seen, s => s is SourceState.Failed);
        // A 1.5 s outage against a 500 ms stall timeout: the reissues during the outage hang too.
        Assert.True(seen.Count(s => s is SourceState.Retrying) >= 2, $"the outage did not outlast one stall timeout: {trace}");
        Assert.Contains(pauseAt, handler.RangeStarts); // resumed from exactly where the body stopped
    }

    [FfmpegFact]
    public async Task Server_that_dies_mid_stream_ends_with_source_failed()
    {
        var bytes = File.ReadAllBytes(SyntheticClips.HevcEac3Mkv());
        var handler = new FakeHttpHandler(bytes) { DieAt = bytes.Length * 4L / 10 };
        var states = new ConcurrentQueue<SourceState>();
        using var source = OpenOverHttp(handler, new PlaybackEnvironment(false, false), states);

        var result = await MarqueeSourceTests.PlayAsync(source, MarqueeSourceTests.EndTimeout);

        string trace = $"{result} states: [{string.Join(", ", states)}] range starts: [{string.Join(", ", handler.RangeStarts)}]";
        Assert.True(result.Failure is null, $"MediaFailed: {trace}");
        Assert.True(result.Ended, $"playback did not end within {MarqueeSourceTests.EndTimeout.TotalSeconds} s: {trace}");
        Assert.Contains(result.Logs, l => l.Contains("source failed", StringComparison.Ordinal));
        Assert.Contains(result.Logs, l => l.Contains("gave up", StringComparison.Ordinal));
        Assert.IsType<SourceState.Failed>(states.Last());
        await source.PumpExited.WaitAsync(TimeSpan.FromSeconds(5)); // the pump thread stopped: nothing hangs
    }
}
