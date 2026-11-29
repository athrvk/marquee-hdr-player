using System.Runtime.ExceptionServices;

namespace Marquee.Core.IO;

/// <summary>
/// Wraps an <see cref="IByteSource"/> with a bounded read-ahead buffer. A dedicated producer thread is the only
/// code that ever touches the inner source (reads, seeks, Length, CanSeek), so the inner single-caller contract
/// holds. Buffered data is a forward window <c>[Position, Position + buffered]</c>; seeks inside it reuse the
/// buffer, seeks outside it drop the buffer and the producer performs the inner seek.
/// Threading: a single consumer calls Read/Seek/Length/Position; Dispose may come from another thread.
/// </summary>
public sealed class ReadAheadSource : IByteSource
{
    private const int ChunkSize = 64 * 1024;

    private readonly IByteSource _inner;
    private readonly long _capacity;
    private readonly object _gate = new();
    private readonly Queue<byte[]> _chunks = new();
    private readonly Thread _producer;

    private int _headOffset;
    private long _buffered;
    private long _pos;
    private long _writePos;
    private int _generation;
    private long? _pendingSeek;
    private bool _eof;
    private Exception? _error;
    private bool _disposed;
    private bool _metaReady;
    private long _length = -1;
    private bool _canSeek;

    public ReadAheadSource(IByteSource inner, long capacityBytes)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacityBytes);
        _inner = inner;
        _capacity = capacityBytes;
        _producer = new Thread(ProducerLoop) { IsBackground = true, Name = "ReadAheadSource" };
        _producer.Start();
    }

    public long Length
    {
        get
        {
            WaitForMeta();
            return _length;
        }
    }

    public bool CanSeek
    {
        get
        {
            WaitForMeta();
            return _canSeek;
        }
    }

    public long Position
    {
        get
        {
            lock (_gate)
            {
                return _pos;
            }
        }
    }

    public int Read(Span<byte> buffer)
    {
        lock (_gate)
        {
            while (true)
            {
                ThrowIfDisposed();
                if (buffer.IsEmpty)
                {
                    return 0;
                }

                if (_buffered > 0)
                {
                    int copied = 0;
                    while (copied < buffer.Length && _chunks.Count > 0)
                    {
                        byte[] head = _chunks.Peek();
                        int take = Math.Min(buffer.Length - copied, head.Length - _headOffset);
                        head.AsSpan(_headOffset, take).CopyTo(buffer[copied..]);
                        copied += take;
                        _headOffset += take;
                        if (_headOffset == head.Length)
                        {
                            _chunks.Dequeue();
                            _headOffset = 0;
                        }
                    }

                    _buffered -= copied;
                    _pos += copied;
                    Monitor.PulseAll(_gate);
                    return copied;
                }

                if (_error is { } error)
                {
                    ExceptionDispatchInfo.Capture(error).Throw();
                }

                if (_eof)
                {
                    return 0;
                }

                Monitor.Wait(_gate);
            }
        }
    }

    public long Seek(long offset)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        WaitForMeta();
        lock (_gate)
        {
            ThrowIfDisposed();

            if (offset >= _pos && offset <= _writePos)
            {
                DiscardBuffered(offset - _pos);
                _pos = offset;
                Monitor.PulseAll(_gate);
                return offset;
            }

            if (!_canSeek)
            {
                throw new SourceFailedException("source does not support seeking");
            }

            // Outside the window: drop everything; the producer performs the inner seek on its own thread.
            _generation++;
            _chunks.Clear();
            _headOffset = 0;
            _buffered = 0;
            _pos = offset;
            _writePos = offset;
            _pendingSeek = offset;
            _eof = false;
            _error = null;
            Monitor.PulseAll(_gate);
            return offset;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            Monitor.PulseAll(_gate);
        }

        // Disposing the inner source aborts a producer that is blocked in inner.Read.
        _inner.Dispose();
        if (Thread.CurrentThread != _producer)
        {
            _producer.Join();
        }
    }

    private void DiscardBuffered(long count)
    {
        _buffered -= count;
        while (count > 0)
        {
            byte[] head = _chunks.Peek();
            int take = (int)Math.Min(count, head.Length - _headOffset);
            _headOffset += take;
            count -= take;
            if (_headOffset == head.Length)
            {
                _chunks.Dequeue();
                _headOffset = 0;
            }
        }
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    private void WaitForMeta()
    {
        lock (_gate)
        {
            while (!_metaReady)
            {
                ThrowIfDisposed();
                Monitor.Wait(_gate);
            }
        }
    }

    private void ProducerLoop()
    {
        // Length/CanSeek may do I/O (probe) on some sources, so they are read here, on the producer thread.
        try
        {
            long length = _inner.Length;
            bool canSeek = _inner.CanSeek;
            lock (_gate)
            {
                _length = length;
                _canSeek = canSeek;
                _metaReady = true;
                Monitor.PulseAll(_gate);
            }
        }
        catch (Exception e)
        {
            lock (_gate)
            {
                _error = e;
                _metaReady = true;
                Monitor.PulseAll(_gate);
            }
        }

        while (true)
        {
            long? seek;
            int generation;
            int want;
            lock (_gate)
            {
                while (true)
                {
                    if (_disposed)
                    {
                        return;
                    }

                    if (_pendingSeek is not null || (!_eof && _error is null && _buffered < _capacity))
                    {
                        break;
                    }

                    Monitor.Wait(_gate);
                }

                seek = _pendingSeek;
                _pendingSeek = null;
                generation = _generation;
                want = (int)Math.Min(ChunkSize, _capacity - _buffered);
            }

            try
            {
                if (seek is { } target)
                {
                    _inner.Seek(target);
                }

                byte[] chunk = new byte[want];
                int n = _inner.Read(chunk);
                lock (_gate)
                {
                    if (_generation != generation)
                    {
                        continue; // the consumer seeked away while we were reading; discard
                    }

                    if (n <= 0)
                    {
                        _eof = true;
                    }
                    else
                    {
                        if (n < chunk.Length)
                        {
                            Array.Resize(ref chunk, n);
                        }

                        _chunks.Enqueue(chunk);
                        _buffered += n;
                        _writePos += n;
                    }

                    Monitor.PulseAll(_gate);
                }
            }
            catch (Exception e)
            {
                lock (_gate)
                {
                    if (_disposed)
                    {
                        return;
                    }

                    if (_generation == generation)
                    {
                        _error = e;
                        Monitor.PulseAll(_gate);
                    }
                }
            }
        }
    }
}
