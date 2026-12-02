using System.Runtime.ExceptionServices;

namespace Marquee.Core.IO;

/// <summary>
/// Wraps an <see cref="IByteSource"/> with a bounded read-ahead buffer. A dedicated producer thread is the only
/// code that ever reads, seeks or queries the inner source (reads, seeks, Length, CanSeek), so the inner
/// single-caller contract holds; other threads only ever call the inner <see cref="IByteSource.InterruptRead"/>
/// and Dispose, which that contract allows. Buffered data is a forward window <c>[Position, Position + buffered]</c>;
/// seeks inside it reuse the buffer, seeks outside it drop the buffer and the producer performs the inner seek.
/// <para>
/// Interrupts come in two layers:
/// <list type="bullet">
/// <item><see cref="InterruptRead"/> is sticky and consumer-facing: it ends this source's own consumer <see cref="Read"/>
/// in progress (blocked waiting for the producer), or else the next one, with <see cref="ReadInterruptedException"/>;
/// <see cref="ClearInterrupt"/> discards one that is still pending. The producer is left alone and keeps filling.</item>
/// <item>An out-of-window <see cref="Seek"/> (and <see cref="Dispose"/>) interrupts the producer's inner read when it is
/// for a position the consumer has left, so a stalled read is abandoned and the pending seek runs at once.</item>
/// </list>
/// </para>
/// Threading: a single consumer calls Read/Seek/Length/Position; InterruptRead and Dispose may come from any thread.
/// </summary>
public sealed class ReadAheadSource : IByteSource, ISourceHealth
{
    private const int ChunkSize = 64 * 1024;

    /// <summary>
    /// How often a consumer waiting on a stale inner read re-issues the inner interrupt. The first one can land
    /// before the inner read is interruptible (the inner only interrupts a read in progress) and be dropped.
    /// </summary>
    private static readonly TimeSpan RearmInterval = TimeSpan.FromMilliseconds(50);

    private readonly IByteSource _inner;
    private readonly long _capacity;
    private readonly object _gate = new();
    private readonly Queue<byte[]> _chunks = new();
    private readonly Thread _producer;
    private readonly ISourceHealth? _health;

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

    // Consumer side: a Read call is in progress / a sticky InterruptRead is waiting to end a Read.
    private bool _readInProgress;
    private bool _interruptRequested;

    // Producer side: it is inside an inner Seek/Read, for this generation.
    private bool _producerInInner;
    private int _innerGeneration;
    private bool _producerParked; // waiting with nothing to do (buffer full, end of stream or error, no pending seek)

    public ReadAheadSource(IByteSource inner, long capacityBytes)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacityBytes);
        _inner = inner;
        _capacity = capacityBytes;
        _producer = new Thread(ProducerLoop) { IsBackground = true, Name = "ReadAheadSource" };
        if (inner is ISourceHealth health)
        {
            _health = health;
            health.StateChanged += RelayState;
        }

        _producer.Start();
    }

    /// <summary>
    /// The inner source's health events, relayed as they come (on whichever thread the inner raises them, in practice
    /// the producer's), when the inner implements <see cref="ISourceHealth"/>; never raised otherwise.
    /// </summary>
    public event Action<SourceState>? StateChanged;

    private void RelayState(SourceState state)
    {
        var handlers = StateChanged;
        if (handlers is null)
        {
            return;
        }

        foreach (Action<SourceState> handler in handlers.GetInvocationList())
        {
            try
            {
                handler(state);
            }
            catch (Exception)
            {
                // A subscriber must not break reading.
            }
        }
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

    /// <summary>
    /// The bytes buffered ahead of <see cref="Position"/> (the forward window the consumer has not read yet). Safe to read
    /// from any thread, also after Dispose; it takes the gate only briefly.
    /// </summary>
    public long BufferedBytes
    {
        get
        {
            lock (_gate)
            {
                return _buffered;
            }
        }
    }

    /// <summary>The most this source buffers ahead, as constructed. Safe to read from any thread.</summary>
    public long CapacityBytes
    {
        get
        {
            lock (_gate)
            {
                return _capacity;
            }
        }
    }

    /// <summary>True while a consumer <see cref="Read"/> is in progress (for tests: it is then blocked waiting).</summary>
    internal bool IsReadInProgress
    {
        get
        {
            lock (_gate)
            {
                return _readInProgress;
            }
        }
    }

    /// <summary>
    /// True while the producer is parked with nothing to do: the buffer is full, or the inner source ended or failed,
    /// and no seek is pending (for tests: it will not touch the inner source until the consumer makes room or seeks).
    /// </summary>
    internal bool IsProducerParked
    {
        get
        {
            lock (_gate)
            {
                return _producerParked;
            }
        }
    }

    /// <summary>The producer is inside an inner call for a position the consumer has seeked away from.</summary>
    private bool ProducerOnStaleRead => _producerInInner && _innerGeneration != _generation;

    public int Read(Span<byte> buffer)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            if (buffer.IsEmpty)
            {
                return 0;
            }

            _readInProgress = true;
            try
            {
                while (true)
                {
                    ThrowIfDisposed();

                    // Before data: the consumer asked to stop, and returning data instead would lose its interrupt.
                    if (_interruptRequested)
                    {
                        _interruptRequested = false; // used up: it ends exactly this Read
                        throw new ReadInterruptedException();
                    }

                    if (_buffered > 0)
                    {
                        return CopyOut(buffer);
                    }

                    if (_error is { } error)
                    {
                        ExceptionDispatchInfo.Capture(error).Throw();
                    }

                    if (_eof)
                    {
                        return 0;
                    }

                    if (ProducerOnStaleRead)
                    {
                        // Our data waits behind an inner read we already abandoned; keep interrupting it until it ends.
                        _inner.InterruptRead();
                        Monitor.Wait(_gate, RearmInterval);
                    }
                    else
                    {
                        Monitor.Wait(_gate);
                    }
                }
            }
            finally
            {
                _readInProgress = false;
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

            // Abandon the producer's inner read for the old position (it may be stalled), so the seek runs now.
            // Under the gate, so this can only ever reach that stale read, never one for the new position.
            if (ProducerOnStaleRead)
            {
                _inner.InterruptRead();
            }

            Monitor.PulseAll(_gate);
            return offset;
        }
    }

    /// <summary>
    /// Sticky: makes the consumer <see cref="Read"/> in progress, or else the next one, throw
    /// <see cref="ReadInterruptedException"/>. It ends exactly one Read (several interrupts before it are one), and
    /// <see cref="ClearInterrupt"/> discards it. The producer and its inner read are not touched (no data is lost).
    /// Safe from any thread; does nothing after Dispose.
    /// </summary>
    public void InterruptRead()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _interruptRequested = true;
            Monitor.PulseAll(_gate);
        }
    }

    /// <summary>Discards a pending <see cref="InterruptRead"/> that has not ended a Read yet. Consumer thread only.</summary>
    public void ClearInterrupt()
    {
        lock (_gate)
        {
            _interruptRequested = false;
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
            if (_health is not null)
            {
                _health.StateChanged -= RelayState;
            }

            if (_producerInInner)
            {
                _inner.InterruptRead();
            }

            Monitor.PulseAll(_gate);
        }

        // Disposing the inner source also aborts a producer blocked in an inner read that ignores interrupts.
        _inner.Dispose();
        if (Thread.CurrentThread != _producer)
        {
            // An interrupt can land just before the inner read becomes interruptible; re-issue it until the producer ends.
            while (!_producer.Join(RearmInterval))
            {
                lock (_gate)
                {
                    if (_producerInInner)
                    {
                        _inner.InterruptRead();
                    }
                }
            }
        }
    }

    private int CopyOut(Span<byte> buffer)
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

                    _producerParked = true;
                    try
                    {
                        Monitor.Wait(_gate);
                    }
                    finally
                    {
                        _producerParked = false;
                    }
                }

                seek = _pendingSeek;
                _pendingSeek = null;
                generation = _generation;
                want = (int)Math.Min(ChunkSize, _capacity - _buffered);
                _producerInInner = true;
                _innerGeneration = generation;
            }

            byte[] chunk = new byte[want];
            int n = 0;
            Exception? failure = null;
            try
            {
                if (seek is { } target)
                {
                    _inner.Seek(target);
                }

                n = _inner.Read(chunk);
            }
            catch (Exception e)
            {
                failure = e;
            }

            lock (_gate)
            {
                _producerInInner = false;
                if (_disposed)
                {
                    return;
                }

                if (_generation != generation)
                {
                    continue; // the consumer seeked away while we were reading; discard (the pending seek runs next)
                }

                if (failure is ReadInterruptedException)
                {
                    // Not a failure and nothing was read: try again. If the interrupt hit the inner Seek, that seek
                    // may not have happened, so keep it pending (it is the current generation's; nothing newer exists).
                    _pendingSeek ??= seek;
                    continue;
                }

                if (failure is not null)
                {
                    _error = failure;
                }
                else if (n <= 0)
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
    }
}
