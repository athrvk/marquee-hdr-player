using System.Diagnostics;
using System.Net;
using Marquee.Core.IO;

namespace Marquee.Core.Tests.IO;

public class ResilientHttpSourceTests
{
    private static readonly Uri Url = new("http://example.test/media");

    private static readonly ResilienceOptions Fast = new(
        TimeSpan.FromMilliseconds(200),
        [TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(40)],
        TimeSpan.FromSeconds(1),
        1024 * 1024);

    private static byte[] RandomBytes(int count)
    {
        var data = new byte[count];
        new Random(1234).NextBytes(data);
        return data;
    }

    private static byte[] ReadAll(IByteSource source, int chunk = 7 * 1024)
    {
        using var ms = new MemoryStream();
        var buffer = new byte[chunk];
        int n;
        while ((n = source.Read(buffer)) > 0)
        {
            ms.Write(buffer, 0, n);
        }

        return ms.ToArray();
    }

    private static ResilientHttpSource Create(FakeHttpHandler handler, List<SourceState>? states = null)
    {
        var source = new ResilientHttpSource(Url, Fast, handler);
        if (states is not null)
        {
            source.StateChanged += states.Add;
        }

        return source;
    }

    [Fact]
    public void Reads_whole_body_in_order()
    {
        var data = RandomBytes(1_000_000);
        var handler = new FakeHttpHandler(data);
        using var source = Create(handler);

        Assert.Equal(data, ReadAll(source));
        Assert.Equal(data.Length, source.Length);
        Assert.Equal(data.Length, source.Position);
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public void Stall_mid_body_reissues_range_from_same_offset()
    {
        var data = RandomBytes(1_000_000);
        var handler = new FakeHttpHandler(data, FakeStep.StallAfter(300_000));
        using var source = Create(handler);

        Assert.Equal(data, ReadAll(source));
        Assert.Equal(2, handler.RequestCount);
        Assert.Equal(0, handler.RangeStarts[0]);
        Assert.Equal(300_000, handler.RangeStarts[1]);
    }

    [Fact]
    public void Refused_then_ok_retries_and_raises_Retrying()
    {
        var data = RandomBytes(50_000);
        var states = new List<SourceState>();
        var handler = new FakeHttpHandler(data, FakeStep.Refuse);
        using var source = Create(handler, states);

        Assert.Equal(data, ReadAll(source));
        var retrying = Assert.IsType<SourceState.Retrying>(states[0]);
        Assert.Equal(1, retrying.Attempt);
        Assert.False(string.IsNullOrEmpty(retrying.Reason));
        Assert.IsType<SourceState.Streaming>(states[^1]);
    }

    [Fact]
    public void Throwing_StateChanged_handler_does_not_corrupt_the_stream()
    {
        var data = RandomBytes(50_000);
        var handler = new FakeHttpHandler(data, FakeStep.Refuse);
        using var source = Create(handler);
        source.StateChanged += _ => throw new InvalidOperationException("subscriber bug");

        Assert.Equal(data, ReadAll(source));
    }

    [Fact]
    public void Throwing_StateChanged_handler_does_not_replace_SourceFailedException()
    {
        var handler = new FakeHttpHandler(RandomBytes(1000), FakeStep.Status(HttpStatusCode.RequestedRangeNotSatisfiable));
        using var source = Create(handler);
        source.StateChanged += _ => throw new InvalidOperationException("subscriber bug");

        Assert.Throws<SourceFailedException>(() => source.Read(new byte[100]));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public void Http_404_and_503_are_retried(HttpStatusCode code)
    {
        var data = RandomBytes(50_000);
        var handler = new FakeHttpHandler(data, FakeStep.Status(code), FakeStep.Status(code));
        using var source = Create(handler);

        Assert.Equal(data, ReadAll(source));
        Assert.Equal(3, handler.RequestCount);
    }

    [Fact]
    public void Http_416_is_fatal_without_retry()
    {
        var states = new List<SourceState>();
        var handler = new FakeHttpHandler(RandomBytes(1000), FakeStep.Status(HttpStatusCode.RequestedRangeNotSatisfiable));
        using var source = Create(handler, states);

        Assert.Throws<SourceFailedException>(() => source.Read(new byte[100]));
        Assert.Equal(1, handler.RequestCount);
        Assert.IsType<SourceState.Failed>(states[^1]);
    }

    [Fact]
    public void Gives_up_after_GiveUpAfter()
    {
        var states = new List<SourceState>();
        var handler = new FakeHttpHandler(RandomBytes(1000), Enumerable.Repeat(FakeStep.Refuse, 1000).ToArray());
        using var source = Create(handler, states);

        var sw = Stopwatch.StartNew();
        Assert.Throws<SourceFailedException>(() => source.Read(new byte[100]));
        sw.Stop();

        Assert.True(sw.Elapsed < Fast.GiveUpAfter + TimeSpan.FromMilliseconds(500), $"took {sw.Elapsed}");
        Assert.True(sw.Elapsed >= Fast.GiveUpAfter - TimeSpan.FromMilliseconds(50), $"gave up too early: {sw.Elapsed}");
        Assert.True(handler.RequestCount > 2, $"only {handler.RequestCount} requests");
        Assert.IsType<SourceState.Failed>(states[^1]);
        Assert.Throws<SourceFailedException>(() => source.Read(new byte[100]));
    }

    [Fact]
    public void Eof_returns_zero_without_retry()
    {
        var data = RandomBytes(10_000);
        var handler = new FakeHttpHandler(data);
        using var source = Create(handler);

        Assert.Equal(data, ReadAll(source));
        Assert.Equal(0, source.Read(new byte[100]));
        Assert.Equal(0, source.Read(new byte[100]));
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public void Server_ignoring_range_plays_from_zero_but_seek_fails()
    {
        var data = RandomBytes(100_000);
        var handler = new FakeHttpHandler(data, FakeStep.IgnoreRange);
        using var source = Create(handler);

        var first = new byte[1000];
        Assert.True(source.Read(first) > 0);
        Assert.False(source.CanSeek);

        var ex = Assert.Throws<SourceFailedException>(() => source.Seek(50_000));
        Assert.Contains("seeking", ex.Message);
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public void Server_ignoring_range_reads_whole_body_from_zero()
    {
        var data = RandomBytes(100_000);
        var handler = new FakeHttpHandler(data, FakeStep.IgnoreRange);
        using var source = Create(handler);

        Assert.Equal(data, ReadAll(source));
        Assert.False(source.CanSeek);
    }

    [Fact]
    public void Unknown_length_reports_minus_one_and_reads_to_end()
    {
        var data = RandomBytes(80_000);
        var handler = new FakeHttpHandler(data, FakeStep.NoLength);
        using var source = Create(handler);

        Assert.Equal(-1, source.Length);
        Assert.Equal(data, ReadAll(source));
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public void Headers_never_arrive_counts_as_stall_and_retries()
    {
        var data = RandomBytes(50_000);
        var handler = new FakeHttpHandler(data, FakeStep.HangHeaders);
        using var source = Create(handler);

        Assert.Equal(data, ReadAll(source));
        Assert.Equal(2, handler.RequestCount);
    }

    [Fact]
    public void Seek_reissues_range_at_new_offset()
    {
        var data = RandomBytes(100_000);
        var handler = new FakeHttpHandler(data);
        using var source = Create(handler);

        source.Read(new byte[10]);
        Assert.Equal(70_000, source.Seek(70_000));
        Assert.Equal(data[70_000..], ReadAll(source));
        Assert.Equal(70_000, handler.RangeStarts[^1]);
    }

    [Fact]
    public void Give_up_does_not_overshoot_by_the_stall_timeout()
    {
        // The give-up clock starts at the first failure (the first Retrying); every later wait for the server is cut
        // to what is left of GiveUpAfter, so the source fails about 1 s after that, not up to a stall timeout later.
        var options = new ResilienceOptions(
            TimeSpan.FromMilliseconds(800),
            [TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(40)],
            TimeSpan.FromSeconds(1),
            1024 * 1024);
        var handler = new FakeHttpHandler(RandomBytes(1000), Enumerable.Repeat(FakeStep.HangHeaders, 100).ToArray());
        using var source = new ResilientHttpSource(Url, options, handler);
        var clock = Stopwatch.StartNew();
        var states = new List<(TimeSpan At, SourceState State)>();
        source.StateChanged += s => states.Add((clock.Elapsed, s));

        Assert.Throws<SourceFailedException>(() => source.Read(new byte[100]));

        var firstRetry = states.First(s => s.State is SourceState.Retrying).At;
        var failed = Assert.Single(states, s => s.State is SourceState.Failed).At;
        var giveUp = failed - firstRetry;
        // 1.0–1.3 s, less 20 ms at the low end: the source's clock starts just before it raises the first Retrying,
        // so this handler's timestamp of that event is a few ms late.
        Assert.True(
            giveUp >= TimeSpan.FromSeconds(0.98) && giveUp <= TimeSpan.FromSeconds(1.3),
            $"failed {giveUp.TotalMilliseconds:0} ms after the first retry; states: " +
            string.Join(", ", states.Select(s => $"{s.At.TotalMilliseconds:0} ms {s.State}")));
    }

    [Fact]
    public void Short_206_is_reissued_without_backoff_or_retrying()
    {
        // A long backoff makes any retry obvious in the elapsed time.
        var options = Fast with { Backoff = [TimeSpan.FromMilliseconds(300)] };
        const int cap = 64 * 1024;
        var data = RandomBytes(1_000_000);
        var handler = new FakeHttpHandler(data) { MaxResponseBytes = cap };
        var states = new List<SourceState>();
        using var source = new ResilientHttpSource(Url, options, handler);
        source.StateChanged += states.Add;

        var watch = Stopwatch.StartNew();
        var read = ReadAll(source);
        watch.Stop();

        Assert.Equal(data, read);
        Assert.Empty(states);
        Assert.Equal((data.Length + cap - 1) / cap, handler.RequestCount);
        Assert.All(handler.RangeStarts.Select((start, i) => (start, i)), r => Assert.Equal((long)r.i * cap, r.start));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1), $"took {watch.Elapsed}");
    }
}
