using Marquee.Core.IO;

namespace Marquee.Core.Tests.IO;

public class ReadAheadSourceTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private static byte[] MakeData(int n)
    {
        var data = new byte[n];
        new Random(42).NextBytes(data);
        return data;
    }

    private static void WaitUntil(Func<bool> condition)
    {
        Assert.True(SpinWait.SpinUntil(condition, Timeout), "condition not reached in time");
    }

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

        // Nothing consumed: producer fills exactly to capacity and stops.
        WaitUntil(() => inner.BytesServed >= capacity);
        Thread.Sleep(100);
        Assert.Equal(capacity, inner.BytesServed);

        // Consuming opens room for exactly that much more.
        ReadExactly(ra, 100);
        WaitUntil(() => inner.BytesServed >= 100 + capacity);
        Thread.Sleep(100);
        Assert.Equal(100 + capacity, inner.BytesServed);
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
    public void Dispose_aborts_blocked_producer_promptly()
    {
        var inner = new MemorySource(MakeData(1_000)) { BlockAfterBytes = 100 };
        var ra = new ReadAheadSource(inner, 10_000);
        ReadExactly(ra, 100);
        WaitUntil(() => inner.IsBlocked);

        var disposeTask = Task.Run(ra.Dispose);
        Assert.True(disposeTask.Wait(Timeout), "Dispose did not return");
        Assert.Throws<ObjectDisposedException>(() => ra.Read(new byte[1]));
    }

    private sealed class MemorySource(byte[] data) : IByteSource
    {
        private readonly ManualResetEventSlim _unblock = new(false);
        private long _pos;
        private long _served;
        private int _seekCalls;
        private int _inCall;
        private volatile bool _concurrent;
        private volatile bool _blocked;

        public long FailAfterBytes { get; init; } = -1;
        public long BlockAfterBytes { get; init; } = -1;
        public long BytesServed => Interlocked.Read(ref _served);
        public int SeekCalls => Volatile.Read(ref _seekCalls);
        public bool ConcurrentAccessDetected => _concurrent;
        public bool IsBlocked => _blocked;

        public long Length => data.Length;
        public bool CanSeek => true;
        public long Position => _pos;

        public int Read(Span<byte> buffer)
        {
            Enter();
            try
            {
                if (FailAfterBytes >= 0 && _pos >= FailAfterBytes)
                {
                    throw new SourceFailedException("boom");
                }

                if (BlockAfterBytes >= 0 && _pos >= BlockAfterBytes)
                {
                    _blocked = true;
                    _unblock.Wait();
                    throw new ObjectDisposedException(nameof(MemorySource));
                }

                long limit = data.Length;
                if (FailAfterBytes >= 0) limit = Math.Min(limit, FailAfterBytes);
                if (BlockAfterBytes >= 0) limit = Math.Min(limit, BlockAfterBytes);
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
                _pos = offset;
                return offset;
            }
            finally
            {
                Exit();
            }
        }

        public void Dispose() => _unblock.Set();

        private void Enter()
        {
            if (Interlocked.Increment(ref _inCall) > 1) _concurrent = true;
        }

        private void Exit() => Interlocked.Decrement(ref _inCall);
    }
}
