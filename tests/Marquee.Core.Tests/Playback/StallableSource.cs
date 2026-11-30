using Marquee.Core.IO;

namespace Marquee.Core.Tests.Playback;

/// <summary>
/// A file source whose reads and seeks can be held, like a server that stopped responding: while stalled, every call
/// waits (counted in <see cref="HeldCalls"/>) until <see cref="Release"/>, or throws once interrupted (the interrupt
/// is kept until <see cref="ClearInterrupt"/>). Held by a signal, never by a clock.
/// </summary>
internal sealed class StallableSource(string path) : IByteSource
{
    private readonly FileByteSource _inner = new(path);
    private readonly object _gate = new();
    private bool _stalled;
    private long? _stallFrom;
    private bool _interrupted;
    private int _held;
    private int _interrupts;

    public long Length => _inner.Length;
    public bool CanSeek => _inner.CanSeek;
    public long Position => _inner.Position;

    /// <summary>How many calls have started waiting on the stall.</summary>
    public int HeldCalls
    {
        get { lock (_gate) return _held; }
    }

    /// <summary>
    /// How many times <see cref="InterruptRead"/> was called. Only <c>PacketPump.SeekAsync</c> calls it, and only after
    /// the seek's Starting request has opened its deferral (and counted as starvation): once this grows, a seek is in
    /// flight for certain, and while the stall holds it can't complete.
    /// </summary>
    public int Interrupts
    {
        get { lock (_gate) return _interrupts; }
    }

    public void Stall()
    {
        lock (_gate) _stalled = true;
    }

    /// <summary>From now on, reads that reach <paramref name="offset"/> are held (they stop there) until <see cref="Release"/>.</summary>
    public void StallFrom(long offset)
    {
        lock (_gate) _stallFrom = offset;
    }

    public void Release()
    {
        lock (_gate)
        {
            _stalled = false;
            _stallFrom = null;
            Monitor.PulseAll(_gate);
        }
    }

    private bool Holds(bool read) => _stalled || (read && _stallFrom is { } from && _inner.Position >= from);

    private void Gate(bool read = false)
    {
        lock (_gate)
        {
            if (!Holds(read)) return;
            _held++;
            while (Holds(read))
            {
                if (_interrupted) throw new ReadInterruptedException();
                Monitor.Wait(_gate);
            }
        }
    }

    public int Read(Span<byte> buffer)
    {
        Gate(read: true);
        long? from;
        lock (_gate) from = _stallFrom;
        if (from is { } f && _inner.Position < f && _inner.Position + buffer.Length > f)
            buffer = buffer[..(int)(f - _inner.Position)]; // stop exactly at the stall offset
        return _inner.Read(buffer);
    }

    public long Seek(long offset)
    {
        Gate();
        return _inner.Seek(offset);
    }

    public void InterruptRead()
    {
        lock (_gate)
        {
            _interrupts++;
            _interrupted = true;
            Monitor.PulseAll(_gate);
        }
    }

    public void ClearInterrupt()
    {
        lock (_gate) _interrupted = false;
    }

    public void Dispose()
    {
        Release();
        _inner.Dispose();
    }
}
