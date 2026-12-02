using System.Net;
using Marquee.Core.IO;

namespace Marquee.Core.Tests.IO;

/// <summary>
/// Every source here runs on a <see cref="TestClock"/>: no stall timeout, backoff or give-up ever elapses unless the
/// test advances the clock, and it only does so while the source is provably parked on the timer it advances to.
/// </summary>
public class ResilientHttpSourceTests
{
    private static readonly Uri Url = new("http://example.test/media");

    /// <summary>The spec values (stall 8 s, backoff 0.5/1/2/4 s then 4 s, give up after 90 s).</summary>
    private static readonly ResilienceOptions Spec = ResilienceOptions.Default;

    /// <summary>No backoff delay: for tests about what is retried, not about when.</summary>
    private static readonly ResilienceOptions NoBackoff = Spec with { Backoff = [] };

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

    /// <summary>
    /// Runs a source call on a worker thread under the hang guard. On a clock that never moves, a regression that
    /// retries would park forever: this turns that into a failure instead of a hung test run.
    /// </summary>
    private static T Bounded<T>(Func<T> call, string what = "a source call") => Guard.Result(Task.Run(call), what);

    /// <summary>Like <see cref="Bounded"/>, for a call that must throw <typeparamref name="TException"/>.</summary>
    private static TException BoundedThrows<TException>(Action call)
        where TException : Exception => Assert.IsType<TException>(Bounded(() => Record.Exception(call)));

    /// <summary>Reads to the end on a worker thread (the test thread stays free to drive the clock).</summary>
    private static Task<byte[]> ReadAllInBackground(IByteSource source) => Task.Run(() => ReadAll(source));

    /// <summary>Reads into <paramref name="sink"/> until a Read throws; returns that exception (null at the end of the stream).</summary>
    private static Exception? ReadUntilThrows(IByteSource source, MemoryStream sink)
    {
        var buffer = new byte[16 * 1024];
        try
        {
            int n;
            while ((n = source.Read(buffer)) > 0)
            {
                sink.Write(buffer, 0, n);
            }

            return null;
        }
        catch (Exception e)
        {
            return e;
        }
    }

    /// <summary>
    /// Records the source's states with their fake times and, for each Retrying, how many timers the clock had created
    /// when it was raised: the next timer after that is the backoff delay of that retry.
    /// </summary>
    private sealed class Probe
    {
        private readonly object _gate = new();
        private readonly TestClock _clock;
        private readonly List<(DateTimeOffset At, SourceState State)> _states = [];
        private readonly List<int> _timersAtRetry = [];

        public Probe(ResilientHttpSource source, TestClock clock)
        {
            _clock = clock;
            source.StateChanged += s =>
            {
                lock (_gate)
                {
                    _states.Add((clock.GetUtcNow(), s));
                    if (s is SourceState.Retrying)
                    {
                        _timersAtRetry.Add(clock.TimersCreated);
                    }
                }
            };
        }

        public List<(DateTimeOffset At, SourceState State)> Timeline
        {
            get
            {
                lock (_gate)
                {
                    return [.. _states];
                }
            }
        }

        public List<SourceState> States => [.. Timeline.Select(s => s.State)];

        /// <summary>
        /// Waits until retry number <paramref name="attempt"/> has armed its backoff timer and returns it, or returns
        /// null when <paramref name="reader"/> finished first. Once it is armed, the source is parked on it.
        /// </summary>
        public TestClock.ArmedTimer? WaitForBackoff(int attempt, Task reader)
        {
            Guard.WaitUntil(() => reader.IsCompleted || BackoffArmed(attempt), $"retry {attempt}'s backoff");
            lock (_gate)
            {
                return BackoffArmed(attempt) ? _clock.Timer(_timersAtRetry[attempt - 1]) : null;
            }
        }

        private bool BackoffArmed(int attempt)
        {
            lock (_gate)
            {
                return _timersAtRetry.Count >= attempt && _clock.TimersCreated > _timersAtRetry[attempt - 1];
            }
        }
    }

    private sealed record Rig(ResilientHttpSource Source, TestClock Clock, Probe Probe) : IDisposable
    {
        public void Dispose() => Source.Dispose();
    }

    private static Rig Create(FakeHttpHandler handler, ResilienceOptions? options = null)
    {
        var clock = new TestClock();
        var source = new ResilientHttpSource(Url, options ?? Spec, handler, clock);
        return new Rig(source, clock, new Probe(source, clock));
    }

    /// <summary>Once the source hangs on the server for the <paramref name="hang"/>th time, fires that wait's stall timeout.</summary>
    private static TestClock.ArmedTimer FireStall(FakeHttpHandler handler, TestClock clock, int hang)
    {
        Guard.WaitUntil(() => handler.HangsEntered == hang, $"hang {hang}");
        var stall = clock.LastTimer; // armed just before the request or body read that is now hanging
        clock.AdvanceTo(stall);
        return stall;
    }

    [Fact]
    public void Reads_whole_body_in_order()
    {
        var data = RandomBytes(1_000_000);
        var handler = new FakeHttpHandler(data);
        using var rig = Create(handler);
        var (source, _, probe) = rig;

        Assert.Equal(data, Bounded(() => ReadAll(source)));
        Assert.Equal(data.Length, Bounded(() => source.Length));
        Assert.Equal(data.Length, source.Position);
        Assert.Equal(1, handler.RequestCount);
        Assert.Empty(probe.States);
    }

    [Fact]
    public void Stall_mid_body_reissues_range_from_same_offset()
    {
        var data = RandomBytes(1_000_000);
        var handler = new FakeHttpHandler(data, FakeStep.StallAfter(300_000));
        using var rig = Create(handler);
        var (source, clock, probe) = rig;

        var reader = ReadAllInBackground(source);
        var stall = FireStall(handler, clock, hang: 1);
        Assert.Equal(Spec.StallTimeout, stall.DueTime);
        var backoff = probe.WaitForBackoff(1, reader) ?? throw new Xunit.Sdk.XunitException("no retry");
        Assert.Equal(Spec.BackoffFor(1), backoff.DueTime);
        clock.AdvanceTo(backoff);

        Assert.Equal(data, Guard.Result(reader, "reading after the retry"));
        Assert.Equal([0L, 300_000L], handler.RangeStarts);
        Assert.Collection(
            probe.States,
            s => Assert.Equal(1, Assert.IsType<SourceState.Retrying>(s).Attempt),
            s => Assert.IsType<SourceState.Streaming>(s));
    }

    [Fact]
    public void Refused_then_ok_retries_and_raises_Retrying()
    {
        var data = RandomBytes(50_000);
        var handler = new FakeHttpHandler(data, FakeStep.Refuse);
        using var rig = Create(handler, NoBackoff);
        var (source, _, probe) = rig;

        Assert.Equal(data, Guard.Result(ReadAllInBackground(source), "reading"));
        var states = probe.States;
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
        using var rig = Create(handler, NoBackoff);
        var (source, _, probe) = rig;
        source.StateChanged += _ => throw new InvalidOperationException("subscriber bug");

        Assert.Equal(data, Guard.Result(ReadAllInBackground(source), "reading"));
        Assert.IsType<SourceState.Retrying>(probe.States[0]); // the throwing handler really was called
    }

    [Fact]
    public void Throwing_StateChanged_handler_does_not_replace_SourceFailedException()
    {
        var handler = new FakeHttpHandler(RandomBytes(1000), FakeStep.Status(HttpStatusCode.RequestedRangeNotSatisfiable));
        using var rig = Create(handler);
        var (source, _, _) = rig;
        source.StateChanged += _ => throw new InvalidOperationException("subscriber bug");

        BoundedThrows<SourceFailedException>(() => source.Read(new byte[100]));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public void Http_404_and_503_are_retried(HttpStatusCode code)
    {
        var data = RandomBytes(50_000);
        var handler = new FakeHttpHandler(data, FakeStep.Status(code), FakeStep.Status(code));
        using var rig = Create(handler, NoBackoff);
        var (source, _, probe) = rig;

        Assert.Equal(data, Guard.Result(ReadAllInBackground(source), "reading"));
        Assert.Equal(3, handler.RequestCount);
        Assert.Equal(2, probe.States.Count(s => s is SourceState.Retrying));
    }

    [Fact]
    public void Http_416_is_fatal_without_retry()
    {
        var handler = new FakeHttpHandler(RandomBytes(1000), FakeStep.Status(HttpStatusCode.RequestedRangeNotSatisfiable));
        using var rig = Create(handler);
        var (source, _, probe) = rig;

        BoundedThrows<SourceFailedException>(() => source.Read(new byte[100]));
        Assert.Equal(1, handler.RequestCount);
        Assert.IsType<SourceState.Failed>(Assert.Single(probe.States));
    }

    [Fact]
    public void Backoff_follows_the_spec_schedule_and_gives_up_after_GiveUpAfter()
    {
        // Every connection is refused at once, so the only waits are the backoffs: 0.5, 1, 2, 4, then 4 s repeating,
        // the last one cut to what is left of the 90 s. The source fails exactly when that last backoff ends, not before.
        var handler = new FakeHttpHandler(RandomBytes(1000), Enumerable.Repeat(FakeStep.Refuse, 1000).ToArray());
        using var rig = Create(handler);
        var (source, clock, probe) = rig;

        var reader = Task.Run(() => Record.Exception(() => source.Read(new byte[100])));
        DateTimeOffset? start = null;
        for (int attempt = 1; ; attempt++)
        {
            var backoff = probe.WaitForBackoff(attempt, reader);
            Assert.NotNull(backoff); // the reader cannot finish while parked on a backoff that has not elapsed
            start ??= backoff.ArmedAt; // the give-up clock starts at the first failure, just before the first backoff
            TimeSpan elapsed = backoff.ArmedAt - start.Value;
            TimeSpan left = Spec.GiveUpAfter - elapsed;
            Assert.Equal(Spec.BackoffFor(attempt) < left ? Spec.BackoffFor(attempt) : left, backoff.DueTime);

            if (backoff.DueTime < left)
            {
                clock.AdvanceTo(backoff);
                continue;
            }

            // The last backoff ends exactly at the give-up limit. One tick before it nothing has happened yet...
            clock.Advance(backoff.DueTime - TimeSpan.FromTicks(1));
            Assert.False(reader.IsCompleted, "the source gave up before GiveUpAfter");
            Assert.DoesNotContain(probe.States, s => s is SourceState.Failed);

            // ...and at the limit the next refusal fails the source for good.
            clock.Advance(TimeSpan.FromTicks(1));
            Assert.IsType<SourceFailedException>(Guard.Result(reader, "giving up"));
            break;
        }

        var (failedAt, failed) = probe.Timeline[^1];
        Assert.IsType<SourceState.Failed>(failed);
        Assert.Equal(Spec.GiveUpAfter, failedAt - start!.Value);
        Assert.True(handler.RequestCount > 2, $"only {handler.RequestCount} requests");
        BoundedThrows<SourceFailedException>(() => source.Read(new byte[100]));
    }

    [Fact]
    public void Eof_returns_zero_without_retry()
    {
        var data = RandomBytes(10_000);
        var handler = new FakeHttpHandler(data);
        using var rig = Create(handler);
        var (source, _, _) = rig;

        Assert.Equal(data, Bounded(() => ReadAll(source)));
        Assert.Equal(0, Bounded(() => source.Read(new byte[100])));
        Assert.Equal(0, Bounded(() => source.Read(new byte[100])));
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public void Server_ignoring_range_plays_from_zero_but_seek_fails()
    {
        var data = RandomBytes(100_000);
        var handler = new FakeHttpHandler(data, FakeStep.IgnoreRange);
        using var rig = Create(handler);
        var (source, _, _) = rig;

        var first = new byte[1000];
        Assert.True(Bounded(() => source.Read(first)) > 0);
        Assert.False(source.CanSeek);

        var ex = BoundedThrows<SourceFailedException>(() => source.Seek(50_000));
        Assert.Contains("seeking", ex.Message);
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public void Server_ignoring_range_reads_whole_body_from_zero()
    {
        var data = RandomBytes(100_000);
        var handler = new FakeHttpHandler(data, FakeStep.IgnoreRange);
        using var rig = Create(handler);
        var (source, _, _) = rig;

        Assert.Equal(data, Bounded(() => ReadAll(source)));
        Assert.False(source.CanSeek);
    }

    [Fact]
    public void Unknown_length_reports_minus_one_and_reads_to_end()
    {
        var data = RandomBytes(80_000);
        var handler = new FakeHttpHandler(data, FakeStep.NoLength);
        using var rig = Create(handler);
        var (source, _, _) = rig;

        Assert.Equal(-1, Bounded(() => source.Length));
        Assert.Equal(data, Bounded(() => ReadAll(source)));
        // With the total unknown, the end of the part isn't the end of the file: the next range is asked for, and the
        // server's 416 past the last byte is the end.
        Assert.Equal([0L, data.Length], handler.RangeStarts);
    }

    [Fact]
    public void Headers_never_arrive_counts_as_stall_and_retries()
    {
        var data = RandomBytes(50_000);
        var handler = new FakeHttpHandler(data, FakeStep.HangHeaders);
        using var rig = Create(handler);
        var (source, clock, probe) = rig;

        var reader = ReadAllInBackground(source);
        var stall = FireStall(handler, clock, hang: 1);
        Assert.Equal(Spec.StallTimeout, stall.DueTime);
        clock.AdvanceTo(probe.WaitForBackoff(1, reader) ?? throw new Xunit.Sdk.XunitException("no retry"));

        Assert.Equal(data, Guard.Result(reader, "reading after the retry"));
        Assert.Equal(2, handler.RequestCount);
        Assert.Contains("stalled", Assert.IsType<SourceState.Retrying>(probe.States[0]).Reason);
    }

    [Fact]
    public void Seek_reissues_range_at_new_offset()
    {
        var data = RandomBytes(100_000);
        var handler = new FakeHttpHandler(data);
        using var rig = Create(handler);
        var (source, _, _) = rig;

        Bounded(() => source.Read(new byte[10]));
        Assert.Equal(70_000, Bounded(() => source.Seek(70_000)));
        Assert.Equal(data[70_000..], ReadAll(source));
        Assert.Equal(70_000, handler.RangeStarts[^1]);
    }

    [Fact]
    public void BytesDelivered_counts_every_byte_read_across_seeks()
    {
        var data = RandomBytes(100_000);
        var handler = new FakeHttpHandler(data);
        using var rig = Create(handler);
        var source = rig.Source;
        Assert.Equal(0, source.BytesDelivered);

        Bounded(() => source.Read(new byte[10]));
        Assert.Equal(10, source.BytesDelivered);
        Bounded(() => source.Seek(70_000));
        Assert.Equal(data[70_000..], Bounded(() => ReadAll(source)));

        // Bytes returned, not the position: 10 before the seek and the 30 000 after it.
        Assert.Equal(10 + 30_000, source.BytesDelivered);
        Assert.Equal(100_000, source.Position);
    }

    [Fact]
    public void BytesDelivered_counts_a_stalled_range_once()
    {
        var data = RandomBytes(1_000_000);
        var handler = new FakeHttpHandler(data, FakeStep.StallAfter(300_000));
        using var rig = Create(handler);
        var (source, clock, probe) = rig;

        var reader = ReadAllInBackground(source);
        FireStall(handler, clock, hang: 1);
        clock.AdvanceTo(probe.WaitForBackoff(1, reader) ?? throw new Xunit.Sdk.XunitException("no retry"));

        Assert.Equal(data, Guard.Result(reader, "reading after the retry"));
        Assert.Equal(data.Length, source.BytesDelivered);
    }

    [Fact]
    public void RetryCount_counts_retrying_states()
    {
        // A stall, then data: the attempt number goes back to 0 once bytes flow, the count doesn't.
        var data = RandomBytes(1_000_000);
        var handler = new FakeHttpHandler(data, FakeStep.StallAfter(300_000));
        using var rig = Create(handler);
        var (source, clock, probe) = rig;
        Assert.Equal(0, source.RetryCount);

        var reader = ReadAllInBackground(source);
        FireStall(handler, clock, hang: 1);
        clock.AdvanceTo(probe.WaitForBackoff(1, reader) ?? throw new Xunit.Sdk.XunitException("no retry"));
        Assert.Equal(data, Guard.Result(reader, "reading after the retry"));

        Assert.IsType<SourceState.Streaming>(probe.States[^1]);
        Assert.Equal(1, source.RetryCount);
    }

    [Fact]
    public void RetryCount_adds_up_every_retry()
    {
        var data = RandomBytes(50_000);
        var handler = new FakeHttpHandler(data, FakeStep.Refuse, FakeStep.Refuse);
        using var rig = Create(handler, NoBackoff);
        var (source, _, probe) = rig;

        Assert.Equal(data, Guard.Result(ReadAllInBackground(source), "reading"));

        Assert.Equal(2, source.RetryCount);
        Assert.Equal(probe.States.Count(s => s is SourceState.Retrying), source.RetryCount);
    }

    [Fact]
    public void Give_up_does_not_overshoot_by_the_stall_timeout()
    {
        // Every request's headers hang. The give-up clock starts at the first failure (the first Retrying); later waits
        // for the server are cut to what is left of GiveUpAfter. With a 20 s limit the cycles (backoff + 8 s stall) end
        // 8.5 s, 17.5 s and 19.5 s in, so the last stall is cut to 0.5 s and the source fails exactly 20 s in, not 27.5 s.
        var options = Spec with { GiveUpAfter = TimeSpan.FromSeconds(20) };
        var handler = new FakeHttpHandler(RandomBytes(1000), Enumerable.Repeat(FakeStep.HangHeaders, 100).ToArray());
        using var rig = Create(handler, options);
        var (source, clock, probe) = rig;

        var reader = Task.Run(() => Record.Exception(() => source.Read(new byte[100])));
        var stalls = new List<TestClock.ArmedTimer>();
        for (int attempt = 1; ; attempt++)
        {
            stalls.Add(FireStall(handler, clock, hang: attempt));
            var backoff = probe.WaitForBackoff(attempt, reader);
            if (backoff is null)
            {
                break; // that stall used up the budget: the source failed instead of retrying
            }

            clock.AdvanceTo(backoff);
        }

        Assert.IsType<SourceFailedException>(Guard.Result(reader, "giving up"));
        var timeline = probe.Timeline;
        DateTimeOffset firstRetry = timeline.First(s => s.State is SourceState.Retrying).At;
        DateTimeOffset failed = Assert.Single(timeline, s => s.State is SourceState.Failed).At;
        Assert.Equal(options.GiveUpAfter, failed - firstRetry);

        Assert.Equal(4, stalls.Count);
        Assert.All(stalls.SkipLast(1), s => Assert.Equal(options.StallTimeout, s.DueTime));
        Assert.Equal(TimeSpan.FromSeconds(0.5), stalls[^1].DueTime); // cut to what was left
    }

    [Fact]
    public void Short_206_is_reissued_without_backoff_or_retrying()
    {
        // The clock never moves, so a backoff would park the read for good (and trip the hang guard): finishing at all,
        // with no Retrying, proves the short 206s were reissued at once.
        const int cap = 64 * 1024;
        var data = RandomBytes(1_000_000);
        var handler = new FakeHttpHandler(data) { MaxResponseBytes = cap };
        using var rig = Create(handler);
        var (source, clock, probe) = rig;

        var read = Guard.Result(ReadAllInBackground(source), "reading the short 206s");

        Assert.Equal(data, read);
        Assert.Empty(probe.States);
        Assert.Equal((data.Length + cap - 1) / cap, handler.RequestCount);
        Assert.All(handler.RangeStarts.Select((start, i) => (start, i)), r => Assert.Equal((long)r.i * cap, r.start));
        Assert.All(Enumerable.Range(0, clock.TimersCreated), i => Assert.Equal(Spec.StallTimeout, clock.Timer(i).DueTime));
    }

    [Fact]
    public void A_206_with_an_unknown_total_is_not_the_end()
    {
        // Two ranges, each "bytes a-b/*" with the part's Content-Length: the end of the first part is not the end of the
        // file. The source asks for the rest at once, and only the server's 416 past the last byte ends it. The clock never
        // moves, so finishing at all, with no Retrying or Failed, proves neither request was a retry.
        const int cap = 50_000;
        var data = RandomBytes(2 * cap);
        var handler = new FakeHttpHandler(data) { MaxResponseBytes = cap, UnknownTotal = true };
        using var rig = Create(handler);
        var (source, _, probe) = rig;

        var read = Guard.Result(ReadAllInBackground(source), "reading the unknown-total 206s");

        Assert.Equal(data, read);
        Assert.Equal([0L, cap, data.Length], handler.RangeStarts);
        Assert.Empty(probe.States);
        Assert.Equal(0, Bounded(() => source.Read(new byte[100]))); // still the end, without asking again
        Assert.Equal(3, handler.RequestCount);
    }

    [Fact]
    public void A_206_with_an_unknown_total_reports_unknown_length()
    {
        var data = RandomBytes(80_000);
        var handler = new FakeHttpHandler(data) { UnknownTotal = true };
        using var rig = Create(handler);
        var (source, _, _) = rig;

        Assert.Equal(-1, Bounded(() => source.Length)); // not position + Content-Length: that is the part, not the file
        Assert.Equal(-1, source.FirstResponse!.Length);
    }

    [Fact]
    public void Interrupt_does_not_fail_the_source_or_count_toward_give_up()
    {
        // Three stalled reads, each interrupted after 0.6 s of (fake) waiting: 1.8 s in all, longer than GiveUpAfter
        // (1 s), and each far shorter than the 1 h stall timeout, so only the interrupts end them.
        var options = Spec with { StallTimeout = TimeSpan.FromHours(1), GiveUpAfter = TimeSpan.FromSeconds(1) };
        var data = RandomBytes(1_000_000);
        var handler = new FakeHttpHandler(
            data, FakeStep.StallAfter(100_000), FakeStep.StallAfter(100_000), FakeStep.StallAfter(100_000));
        using var rig = Create(handler, options);
        var (source, clock, probe) = rig;

        var received = new MemoryStream();
        for (int i = 1; i <= 3; i++)
        {
            var reader = Task.Run(() => ReadUntilThrows(source, received));
            int hang = i;
            Guard.WaitUntil(() => handler.HangsEntered == hang, $"stall {i}"); // the read is now blocked in the stalled body
            clock.Advance(TimeSpan.FromSeconds(0.6));
            Assert.False(reader.IsCompleted, $"stall {i}: the read ended before the interrupt");

            source.InterruptRead();
            Assert.IsType<ReadInterruptedException>(Guard.Result(reader, $"stall {i}: the interrupted read"));
            Assert.Equal(i * 100_000L, source.Position);
        }

        // The source neither failed nor gave up: the next reads carry on from where the interrupted one stopped.
        Assert.Null(Guard.Result(Task.Run(() => ReadUntilThrows(source, received)), "reading the rest"));
        Assert.Equal(data, received.ToArray());
        Assert.Equal([0L, 100_000L, 200_000L, 300_000L], handler.RangeStarts);
        Assert.Empty(probe.States);
    }

    [Fact]
    public void Interrupt_with_no_read_in_progress_is_harmless()
    {
        var data = RandomBytes(200_000);
        var handler = new FakeHttpHandler(data);
        using var rig = Create(handler);
        var (source, _, probe) = rig;

        source.InterruptRead();
        var head = new byte[10_000];
        Assert.True(Bounded(() => source.Read(head)) > 0);
        source.InterruptRead();
        source.InterruptRead();

        var received = new MemoryStream();
        received.Write(head, 0, (int)source.Position);
        Assert.Null(Bounded(() => ReadUntilThrows(source, received)));

        Assert.Equal(data, received.ToArray());
        Assert.Equal(1, handler.RequestCount); // the interrupts did not even drop the connection
        Assert.Empty(probe.States);
    }

    [Fact]
    public void Interrupt_during_backoff_ends_the_read_without_waiting_it_out()
    {
        // The clock never moves, so the backoff never ends: only the interrupt can end the read.
        var data = RandomBytes(50_000);
        var handler = new FakeHttpHandler(data, FakeStep.Refuse);
        using var rig = Create(handler);
        var (source, clock, probe) = rig;

        var received = new MemoryStream();
        var reader = Task.Run(() => ReadUntilThrows(source, received));
        var backoff = probe.WaitForBackoff(1, reader); // the read is now parked on the backoff
        Assert.NotNull(backoff);

        source.InterruptRead();
        Assert.IsType<ReadInterruptedException>(Guard.Result(reader, "the read interrupted in its backoff"));
        Assert.False(backoff.Fired);

        Assert.Null(Guard.Result(Task.Run(() => ReadUntilThrows(source, received)), "reading the rest"));
        Assert.Equal(data, received.ToArray());
        Assert.Single(probe.States, s => s is SourceState.Retrying); // only the real failure raised Retrying
        Assert.Equal(TimeSpan.Zero, clock.GetUtcNow() - backoff.ArmedAt);
    }

    [Fact]
    public void Interrupt_while_waiting_for_headers_ends_the_read()
    {
        // The clock never moves, so the stall timeout never fires: only the interrupt can end the read.
        var data = RandomBytes(50_000);
        var handler = new FakeHttpHandler(data, FakeStep.HangHeaders);
        using var rig = Create(handler);
        var (source, clock, probe) = rig;

        var received = new MemoryStream();
        var reader = Task.Run(() => ReadUntilThrows(source, received));
        Guard.WaitUntil(() => handler.HangsEntered == 1, "the headers hang"); // waiting for headers that never come
        var stall = clock.LastTimer;

        source.InterruptRead();
        Assert.IsType<ReadInterruptedException>(Guard.Result(reader, "the read interrupted waiting for headers"));
        Assert.False(stall.Fired);

        Assert.Null(Guard.Result(Task.Run(() => ReadUntilThrows(source, received)), "reading the rest"));
        Assert.Equal(data, received.ToArray());
        Assert.Empty(probe.States);
    }

    [Fact]
    public void First_response_info_carries_length_file_name_and_media_type()
    {
        var handler = new FakeHttpHandler(RandomBytes(64 * 1024))
        {
            ContentDisposition = "attachment; filename=\"Northbound.S01E03.mkv\"",
            MediaType = "video/x-matroska",
        };
        using var rig = Create(handler);

        Assert.Null(rig.Source.FirstResponse);
        Bounded(() => rig.Source.Read(new byte[1024]));

        Assert.Equal(new HttpResponseInfo(65536, "Northbound.S01E03.mkv", "video/x-matroska"), rig.Source.FirstResponse);
    }

    [Fact]
    public void Filename_star_wins_over_filename()
    {
        var handler = new FakeHttpHandler(RandomBytes(4096))
        {
            ContentDisposition = "attachment; filename=\"x.mkv\"; filename*=UTF-8''Northbound%20S01E03.mkv",
        };
        using var rig = Create(handler);

        Bounded(() => rig.Source.Read(new byte[16]));

        Assert.Equal("Northbound S01E03.mkv", rig.Source.FirstResponse?.FileName);
    }

    [Fact]
    public void First_response_info_is_kept_after_a_seek()
    {
        var handler = new FakeHttpHandler(RandomBytes(64 * 1024))
        {
            ContentDisposition = "attachment; filename=\"Northbound.S01E03.mkv\"",
        };
        using var rig = Create(handler);
        Bounded(() => rig.Source.Read(new byte[16]));
        var before = rig.Source.FirstResponse;

        Bounded(() => rig.Source.Seek(4096));
        Bounded(() => rig.Source.Read(new byte[16]));

        Assert.NotNull(before);
        Assert.Same(before, rig.Source.FirstResponse);
        Assert.Equal(2, handler.RequestCount);
    }

    [Fact]
    public void No_content_disposition_gives_no_file_name()
    {
        using var rig = Create(new FakeHttpHandler(RandomBytes(4096)));

        Bounded(() => rig.Source.Read(new byte[16]));

        Assert.NotNull(rig.Source.FirstResponse);
        Assert.Null(rig.Source.FirstResponse!.FileName);
        Assert.Null(rig.Source.FirstResponse.MediaType);
    }

    [Fact]
    public void Folder_parts_are_stripped_from_the_file_name()
    {
        var handler = new FakeHttpHandler(RandomBytes(4096))
        {
            ContentDisposition = "attachment; filename=\"some/dir\\Northbound.S01E03.mkv\"",
        };
        using var rig = Create(handler);

        Bounded(() => rig.Source.Read(new byte[16]));

        Assert.Equal("Northbound.S01E03.mkv", rig.Source.FirstResponse?.FileName);
    }
}
