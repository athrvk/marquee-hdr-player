using Marquee.Core.IO;

namespace Marquee.Core.Tests.IO;

public class ReadAheadSourceTests
{
    private static byte[] MakeData(int n)
    {
        var data = new byte[n];
        new Random(42).NextBytes(data);
        return data;
    }

    /// <summary>A condition wait with only a hang guard (see <see cref="Guard"/>).</summary>
    private static void WaitUntil(Func<bool> condition, string what = "condition") => Guard.WaitUntil(condition, what);

    private static byte[] ReadExactly(IByteSource source, int count)
    {
        var result = new byte[count];
        int got = 0;
        while (got < count)
        {
            int n = source.Read(result.AsSpan(got));
            Assert.True(n > 0, "unexpected end of stream");
            got += n;
        }

        return result;
    }

    [Fact]
    public void Data_through_readahead_equals_source()
    {
        byte[] data = MakeData(300_000);
        using var ra = new ReadAheadSource(new MemorySource(data), 10_000);

        Assert.Equal(data.Length, ra.Length);
        Assert.True(ra.CanSeek);

        var all = new List<byte>();
        var buf = new byte[7_777];
        int n;
        while ((n = ra.Read(buf)) > 0)
        {
            all.AddRange(buf.AsSpan(0, n).ToArray());
        }

        Assert.Equal(data, all.ToArray());
        Assert.Equal(data.Length, ra.Position);
        Assert.Equal(0, ra.Read(buf));
    }

    [Fact]
    public void Never_buffers_more_than_capacity_ahead()
    {
        const int capacity = 1_000;
        byte[] data = MakeData(100_000);
        var inner = new MemorySource(data);
        using var ra = new ReadAheadSource(inner, capacity);

        // Nothing consumed: producer fills exactly to capacity and parks. Parked means it has nothing left to do, so
        // the count is final: it will not read again until the consumer makes room.
        WaitUntil(() => ra.IsProducerParked && inner.BytesServed >= capacity, "the producer filling the buffer");
        Assert.Equal(capacity, inner.BytesServed);

        // Consuming opens room for exactly that much more. (A stale "parked" from before cannot satisfy the wait: the
        // producer must have woken to serve past `capacity`, and then parked again.)
        ReadExactly(ra, 100);
        WaitUntil(() => ra.IsProducerParked && inner.BytesServed >= 100 + capacity, "the producer refilling");
        Assert.Equal(100 + capacity, inner.BytesServed);
    }

    [Fact]
    public void BufferedBytes_reports_the_forward_window()
    {
        const int capacity = 1_000;
        byte[] data = MakeData(100_000);
        var inner = new MemorySource(data);
        using var ra = new ReadAheadSource(inner, capacity);
        Assert.Equal(capacity, ra.CapacityBytes);

        // Parked with nothing consumed: the window is exactly full.
        WaitUntil(() => ra.IsProducerParked && inner.BytesServed >= capacity, "the producer filling the buffer");
        Assert.Equal(capacity, ra.BufferedBytes);

        // Part read: the window shrank by what was read, and once the producer refilled and parked it is full again.
        ReadExactly(ra, 300);
        WaitUntil(() => ra.IsProducerParked && inner.BytesServed >= 300 + capacity, "the producer refilling");
        Assert.Equal(capacity, ra.BufferedBytes);
        Assert.InRange(ra.BufferedBytes, 1, ra.CapacityBytes);

        // A seek inside the window drops what it skips (the producer then refills to the capacity).
        ra.Seek(ra.Position + 400);
        WaitUntil(() => ra.IsProducerParked && inner.BytesServed >= 700 + capacity, "the producer refilling after the seek");
        Assert.Equal(capacity, ra.BufferedBytes);
    }

    [Fact]
    public void BufferedBytes_shrinks_as_the_consumer_reads_a_short_source()
    {
        // 500 bytes in a 1 000-byte window: the producer reads to the end and parks, so only reads move the window.
        byte[] data = MakeData(500);
        var inner = new MemorySource(data);
        using var ra = new ReadAheadSource(inner, 1_000);

        WaitUntil(() => ra.IsProducerParked && inner.BytesServed >= 500, "the producer reading to the end");
        Assert.Equal(500, ra.BufferedBytes);

        ReadExactly(ra, 200);
        Assert.Equal(300, ra.BufferedBytes);
        Assert.Equal(1_000, ra.CapacityBytes);
    }

    [Fact]
    public void BufferedBytes_is_readable_after_dispose()
    {
        var ra = new ReadAheadSource(new MemorySource(MakeData(10_000)), 1_000);
        ra.Dispose();

        Assert.InRange(ra.BufferedBytes, 0, 1_000);
        Assert.Equal(1_000, ra.CapacityBytes);
    }

    [Fact]
    public void Seek_inside_window_does_not_touch_inner()
    {
        byte[] data = MakeData(100_000);
        var inner = new MemorySource(data);
        using var ra = new ReadAheadSource(inner, 5_000);

        ReadExactly(ra, 10);
        WaitUntil(() => inner.BytesServed >= 5_010);
        int seeksBefore = inner.SeekCalls;

        Assert.Equal(2_000, ra.Seek(2_000));
        Assert.Equal(2_000, ra.Position);
        Assert.Equal(data.AsSpan(2_000, 100).ToArray(), ReadExactly(ra, 100));
        Assert.Equal(seeksBefore, inner.SeekCalls);
    }

    [Fact]
    public void Seek_outside_window_drops_buffer_and_seeks_inner()
    {
        byte[] data = MakeData(100_000);
        var inner = new MemorySource(data);
        using var ra = new ReadAheadSource(inner, 5_000);

        ReadExactly(ra, 10);
        WaitUntil(() => inner.BytesServed >= 5_010);
        int seeksBefore = inner.SeekCalls;

        Assert.Equal(60_000, ra.Seek(60_000));
        Assert.Equal(data.AsSpan(60_000, 500).ToArray(), ReadExactly(ra, 500));
        Assert.Equal(seeksBefore + 1, inner.SeekCalls);
        Assert.Equal(60_500, ra.Position);

        // Backwards is also outside the (forward-only) window.
        Assert.Equal(5, ra.Seek(5));
        Assert.Equal(data.AsSpan(5, 100).ToArray(), ReadExactly(ra, 100));
        Assert.Equal(seeksBefore + 2, inner.SeekCalls);
        Assert.False(inner.ConcurrentAccessDetected);
    }

    [Fact]
    public void Inner_failure_surfaces_on_Read()
    {
        byte[] data = MakeData(10_000);
        var inner = new MemorySource(data) { FailAfterBytes = 300 };
        using var ra = new ReadAheadSource(inner, 10_000);

        // Bytes before the failure are still delivered, then the exception surfaces.
        Assert.Equal(data.AsSpan(0, 300).ToArray(), ReadExactly(ra, 300));
        var ex = Assert.Throws<SourceFailedException>(() => ra.Read(new byte[10]));
        Assert.Equal("boom", ex.Reason);
    }

    [Fact]
    public void Dispose_aborts_blocked_producer()
    {
        // The inner read blocks until it is disposed (it is never lifted), so only Dispose can end it.
        var inner = new MemorySource(MakeData(1_000)) { BlockAfterBytes = 100 };
        var ra = new ReadAheadSource(inner, 10_000);
        ReadExactly(ra, 100);
        WaitUntil(() => inner.IsBlocked);

        var disposeTask = Task.Run(ra.Dispose);
        Guard.Completed(disposeTask, "Dispose");
        Assert.Throws<ObjectDisposedException>(() => ra.Read(new byte[1]));
    }

    [Fact]
    public void Seek_outside_window_during_a_stalled_inner_read_completes_while_the_stall_holds()
    {
        // The stall is never lifted: the seek can only complete by abandoning (interrupting) the stalled inner read.
        byte[] data = MakeData(100_000);
        var inner = new MemorySource(data) { BlockAfterBytes = 100, BlockUntilBytes = 200, Interruptible = true };
        using var ra = new ReadAheadSource(inner, 10_000);
        ReadExactly(ra, 100);
        WaitUntil(() => inner.IsBlocked);

        var read = Task.Run(() =>
        {
            ra.Seek(60_000);
            return ReadExactly(ra, 500);
        });

        Assert.Equal(data.AsSpan(60_000, 500).ToArray(), Guard.Result(read, "the seek behind the stalled inner read"));
        Assert.True(inner.InterruptCalls >= 1, "the inner read was never interrupted");
        Assert.False(inner.ConcurrentAccessDetected);
    }

    [Fact]
    public void Seek_interrupt_that_lands_before_the_inner_read_blocks_is_reissued()
    {
        // The producer has left the lock but its inner read is not interruptible yet, so the seek's interrupt is
        // dropped ("only a read in progress"). The consumer, waiting for the new position, must re-issue it.
        byte[] data = MakeData(100_000);
        var inner = new MemorySource(data)
        {
            BlockAfterBytes = 100, BlockUntilBytes = 200, Interruptible = true, HoldBeforeBlocking = true,
        };
        using var ra = new ReadAheadSource(inner, 10_000);
        ReadExactly(ra, 100);
        WaitUntil(() => inner.IsHeld);

        Assert.Equal(60_000, ra.Seek(60_000));
        Assert.True(inner.IgnoredInterrupts >= 1, "the seek's interrupt should have been dropped in this window");
        inner.ReleaseHold();

        // The block is never lifted: the read completes only if the dropped interrupt is re-issued.
        var read = Task.Run(() => ReadExactly(ra, 500));
        Assert.Equal(data.AsSpan(60_000, 500).ToArray(), Guard.Result(read, "re-issuing the dropped interrupt"));
        Assert.False(inner.ConcurrentAccessDetected);
    }

    [Fact]
    public void ReadAhead_InterruptRead_wakes_a_blocked_consumer_Read()
    {
        byte[] data = MakeData(100_000);
        var inner = new MemorySource(data) { BlockAfterBytes = 100, Interruptible = true };
        using var ra = new ReadAheadSource(inner, 10_000);
        ReadExactly(ra, 100);
        WaitUntil(() => inner.IsBlocked);

        var read = Task.Run(() => ra.Read(new byte[10]));
        WaitUntil(() => ra.IsReadInProgress, "the consumer Read blocking");
        ra.InterruptRead();

        // The inner block is not lifted until later, so only the interrupt can end this Read.
        Guard.Completed(read, "waking the blocked Read");
        Assert.IsType<ReadInterruptedException>(read.Exception?.InnerException);

        // Nothing was consumed or failed; the producer's inner read was left alone and the stream carries on.
        Assert.Equal(100, ra.Position);
        Assert.Equal(0, inner.InterruptCalls);
        inner.Lift();
        Assert.Equal(data.AsSpan(100, 500).ToArray(), ReadExactly(ra, 500));
    }

    private static byte[] ReadToEnd(IByteSource source, IEnumerable<byte> head)
    {
        var all = new List<byte>(head);
        var buf = new byte[7_777];
        int n;
        while ((n = source.Read(buf)) > 0)
        {
            all.AddRange(buf.AsSpan(0, n).ToArray());
        }

        return all.ToArray();
    }

    [Fact]
    public void Interrupt_with_no_read_in_progress_ends_the_next_Read()
    {
        // Sticky: an interrupt between reads is kept (never lost), ends exactly the next Read, then is used up.
        byte[] data = MakeData(300_000);
        var inner = new MemorySource(data);
        using var ra = new ReadAheadSource(inner, 10_000);
        byte[] head = ReadExactly(ra, 1_000);

        ra.InterruptRead();
        ra.InterruptRead(); // a second one before any Read is the same single interrupt
        Assert.Throws<ReadInterruptedException>(() => ra.Read(new byte[100]));

        Assert.Equal(1_000, ra.Position);
        Assert.Equal(data, ReadToEnd(ra, head));
        Assert.Equal(0, inner.InterruptCalls); // the consumer interrupt never reaches the inner source
    }

    [Fact]
    public void ClearInterrupt_discards_a_pending_interrupt()
    {
        byte[] data = MakeData(300_000);
        var inner = new MemorySource(data);
        using var ra = new ReadAheadSource(inner, 10_000);
        byte[] head = ReadExactly(ra, 1_000);

        ra.InterruptRead();
        ra.ClearInterrupt();

        Assert.Equal(data, ReadToEnd(ra, head));
        Assert.Equal(0, inner.InterruptCalls);
    }

    [Fact]
    public void Seek_whose_inner_seek_is_interrupted_is_retried()
    {
        // A same-generation interrupt that hits the inner Seek must not drop the pending seek: the producer would
        // otherwise read on from the old inner position and serve those bytes as the new position's.
        byte[] data = MakeData(100_000);
        var inner = new MemorySource(data);
        using var ra = new ReadAheadSource(inner, 5_000);
        ReadExactly(ra, 10);
        WaitUntil(() => inner.BytesServed >= 5_010);

        inner.InterruptNextSeek = true;
        Assert.Equal(60_000, ra.Seek(60_000));

        Assert.Equal(data.AsSpan(60_000, 500).ToArray(), ReadExactly(ra, 500));
        Assert.False(inner.InterruptNextSeek, "the inner seek was never interrupted");
    }

    [Fact]
    public void Dispose_during_a_stalled_inner_read_interrupts_it()
    {
        // This inner read ends only on InterruptRead (not on Dispose, and it is never lifted), so Dispose must interrupt it.
        var inner = new MemorySource(MakeData(1_000)) { BlockAfterBytes = 100, Interruptible = true, DisposeUnblocks = false };
        var ra = new ReadAheadSource(inner, 10_000);
        ReadExactly(ra, 100);
        WaitUntil(() => inner.IsBlocked);

        var dispose = Task.Run(ra.Dispose);
        Guard.Completed(dispose, "Dispose behind the stalled inner read");
        Assert.True(inner.InterruptCalls >= 1);
        Assert.Throws<ObjectDisposedException>(() => ra.Read(new byte[1]));
    }

    [Fact]
    public void Seek_during_a_stalled_http_read_reissues_at_the_new_offset_while_the_stall_holds()
    {
        // The HTTP source runs on a clock that never moves, so its stall timeout never fires, and the server's stall is
        // never released: the seek can only complete, and the new range request start, by interrupting the stalled read.
        byte[] data = MakeData(1_000_000);
        var handler = new FakeHttpHandler(data, FakeStep.StallAfter(200_000));
        var states = new List<SourceState>();
        var clock = new TestClock();
        var http = new ResilientHttpSource(new Uri("http://example.test/media"), ResilienceOptions.Default, handler, clock);
        http.StateChanged += s =>
        {
            lock (states) states.Add(s);
        };
        using var ra = new ReadAheadSource(http, 1024 * 1024);
        Guard.Result(Task.Run(() => ReadExactly(ra, 1_000)), "the first read");
        WaitUntil(() => handler.HangsEntered == 1, "the stalled body read"); // the producer is now blocked in it
        var stall = clock.LastTimer;

        var read = Task.Run(() =>
        {
            ra.Seek(700_000);
            return ReadExactly(ra, 5_000);
        });

        Assert.Equal(data.AsSpan(700_000, 5_000).ToArray(), Guard.Result(read, "the seek behind the stalled HTTP read"));
        Assert.Equal([0L, 700_000L], handler.RangeStarts);
        Assert.Equal(1, handler.HangsEntered);
        Assert.False(stall.Fired, "the stall timeout fired: the seek did not interrupt the stalled read");
        lock (states) Assert.Empty(states);
    }

    /// <summary>
    /// In-memory inner source. It can fail at an offset, or block reads in <c>[BlockAfterBytes, BlockUntilBytes)</c>.
    /// A blocked read ends on Dispose (throws ObjectDisposedException, unless <see cref="DisposeUnblocks"/> is false),
    /// on <see cref="Lift"/> (the block is gone; it reads on), or, when <see cref="Interruptible"/>, on InterruptRead
    /// (throws ReadInterruptedException). InterruptRead only interrupts a read that is blocked right now; any other call
    /// is counted in <see cref="IgnoredInterrupts"/>. With <see cref="HoldBeforeBlocking"/>, the first blocking read
    /// waits, not yet interruptible, until <see cref="ReleaseHold"/>.
    /// </summary>
    private sealed class MemorySource(byte[] data) : IByteSource
    {
        private readonly object _sync = new();
        private long _pos;
        private long _served;
        private int _seekCalls;
        private int _inCall;
        private int _interruptCalls;
        private int _ignoredInterrupts;
        private volatile bool _concurrent;
        private volatile bool _blocked;
        private volatile bool _held;
        private bool _holdReleased;
        private bool _interruptPending;
        private bool _lifted;
        private bool _disposed;

        public long FailAfterBytes { get; init; } = -1;
        public long BlockAfterBytes { get; init; } = -1;
        public long BlockUntilBytes { get; init; } = long.MaxValue;
        public bool Interruptible { get; init; }
        public bool DisposeUnblocks { get; init; } = true;
        public bool HoldBeforeBlocking { get; init; }

        /// <summary>The next Seek throws ReadInterruptedException without moving (an interrupted inner seek).</summary>
        public bool InterruptNextSeek
        {
            get => Volatile.Read(ref _interruptNextSeek);
            set => Volatile.Write(ref _interruptNextSeek, value);
        }

        private bool _interruptNextSeek;
        public long BytesServed => Interlocked.Read(ref _served);
        public int SeekCalls => Volatile.Read(ref _seekCalls);
        public int InterruptCalls => Volatile.Read(ref _interruptCalls);
        public int IgnoredInterrupts => Volatile.Read(ref _ignoredInterrupts);
        public bool ConcurrentAccessDetected => _concurrent;
        public bool IsBlocked => _blocked;
        public bool IsHeld => _held;

        public long Length => data.Length;
        public bool CanSeek => true;
        public long Position => _pos;

        private bool IsLifted
        {
            get
            {
                lock (_sync)
                {
                    return _lifted;
                }
            }
        }

        public int Read(Span<byte> buffer)
        {
            Enter();
            try
            {
                if (FailAfterBytes >= 0 && _pos >= FailAfterBytes)
                {
                    throw new SourceFailedException("boom");
                }

                if (BlocksAt(_pos))
                {
                    Block();
                }

                long limit = data.Length;
                if (FailAfterBytes >= 0) limit = Math.Min(limit, FailAfterBytes);
                if (!IsLifted && BlockAfterBytes >= 0 && _pos < BlockAfterBytes) limit = Math.Min(limit, BlockAfterBytes);
                int n = (int)Math.Min(buffer.Length, limit - _pos);
                if (n <= 0) return 0;
                data.AsSpan((int)_pos, n).CopyTo(buffer);
                _pos += n;
                Interlocked.Add(ref _served, n);
                return n;
            }
            finally
            {
                Exit();
            }
        }

        public long Seek(long offset)
        {
            Enter();
            try
            {
                Interlocked.Increment(ref _seekCalls);
                if (InterruptNextSeek)
                {
                    InterruptNextSeek = false;
                    throw new ReadInterruptedException();
                }

                _pos = offset;
                return offset;
            }
            finally
            {
                Exit();
            }
        }

        public void InterruptRead()
        {
            lock (_sync)
            {
                Interlocked.Increment(ref _interruptCalls);
                if (Interruptible && _blocked)
                {
                    _interruptPending = true;
                    Monitor.PulseAll(_sync);
                }
                else
                {
                    Interlocked.Increment(ref _ignoredInterrupts);
                }
            }
        }

        public void ReleaseHold()
        {
            lock (_sync)
            {
                _holdReleased = true;
                Monitor.PulseAll(_sync);
            }
        }

        public void Lift()
        {
            lock (_sync)
            {
                _lifted = true;
                Monitor.PulseAll(_sync);
            }
        }

        public void Dispose()
        {
            lock (_sync)
            {
                _disposed = true;
                Monitor.PulseAll(_sync);
            }
        }

        private bool BlocksAt(long pos) =>
            !IsLifted && BlockAfterBytes >= 0 && pos >= BlockAfterBytes && pos < BlockUntilBytes;

        private void Block()
        {
            lock (_sync)
            {
                if (HoldBeforeBlocking && !_holdReleased)
                {
                    _held = true;
                    while (!_holdReleased && !_disposed) Monitor.Wait(_sync);
                    _held = false;
                }

                _blocked = true;
                try
                {
                    while (true)
                    {
                        if (_disposed && DisposeUnblocks) throw new ObjectDisposedException(nameof(MemorySource));
                        if (_interruptPending)
                        {
                            _interruptPending = false;
                            throw new ReadInterruptedException();
                        }

                        if (_lifted) return;
                        Monitor.Wait(_sync);
                    }
                }
                finally
                {
                    _blocked = false;
                }
            }
        }

        private void Enter()
        {
            if (Interlocked.Increment(ref _inCall) > 1) _concurrent = true;
        }

        private void Exit() => Interlocked.Decrement(ref _inCall);
    }
}
