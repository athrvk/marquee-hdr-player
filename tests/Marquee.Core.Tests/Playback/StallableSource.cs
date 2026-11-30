using Marquee.Core.Demux;
using Marquee.Core.IO;
using Marquee.Core.Playback;
using Marquee.Core.Tests.IO;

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
    private bool _pastStallFrom;
    private bool _interrupted;
    private int _held;
    private int _waiting;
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

    /// <summary>
    /// True once a seek interrupted the source after <paramref name="interruptsBefore"/> interrupts, the pump took it
    /// (cleared the interrupt), and a call is waiting on the stall right now. Read under one lock, so the three can't tear.
    /// Only the pump thread reads and seeks, and it clears the interrupt only after its interrupted call has left, so the
    /// waiting call is the seek's own (its byte seek or a read after it). It stays true until <see cref="Release"/> or
    /// another interrupt: the pump can't move on while it waits.
    /// </summary>
    public bool HoldsTheSeek(int interruptsBefore)
    {
        lock (_gate) return _interrupts > interruptsBefore && !_interrupted && _waiting > 0;
    }

    public void Stall()
    {
        lock (_gate) _stalled = true;
    }

    /// <summary>
    /// From now on, reads that reach <paramref name="offset"/> going forward are held (they stop there) until
    /// <see cref="Release"/>. An explicit seek to the offset or past it (Matroska reads its Cues at the tail on the first
    /// seek) reads freely until the next seek below it.
    /// </summary>
    public void StallFrom(long offset)
    {
        lock (_gate)
        {
            _stallFrom = offset;
            _pastStallFrom = false;
        }
    }

    /// <summary>
    /// Pins the end of the media: sequential reading is held from the byte where the video reaches
    /// <paramref name="videoTime"/>, so playback starves there instead of ending, until <see cref="Release"/>. Call it
    /// after <paramref name="source"/> opened and before it is played: nothing consumes then, so the pump reads ahead
    /// only as far as its queues allow and goes idle; the pin must lie beyond that (asserted), and the media before
    /// <paramref name="videoTime"/> stays readable. With Matroska, pin before the last keyframe: a seek that lands on the
    /// last indexed keyframe makes FFmpeg scan on to the end for a later one, and the pin would hold that scan.
    /// </summary>
    public void PinEnd(MarqueeSource source, TimeSpan videoTime)
    {
        long pin = OffsetAfterVideo(path, videoTime);
        Guard.WaitUntil(() => source.IsPumpIdle, "the pump filling its queues before the end pin");
        lock (_gate)
        {
            Assert.True(_inner.Position < pin && pin < _inner.Length,
                $"the end pin at {pin} (video {videoTime}) must lie past the pump's read-ahead ({_inner.Position}) and before the end ({_inner.Length})");
            _stallFrom = pin;
            _pastStallFrom = false;
        }
    }

    /// <summary>The byte position at which a demuxer reading <paramref name="file"/> from the start has returned its first video packet at or after <paramref name="videoTime"/>.</summary>
    private static long OffsetAfterVideo(string file, TimeSpan videoTime)
    {
        using var bytes = new FileByteSource(file);
        using var demuxer = MediaDemuxer.Open(bytes);
        int video = demuxer.Streams.First(s => s.Kind == StreamKind.Video).Index;
        while (demuxer.TryReadPacket(out var packet))
            if (packet.StreamIndex == video && packet.Timestamp >= videoTime) return bytes.Position;
        throw new InvalidOperationException($"no video at or after {videoTime} in {Path.GetFileName(file)}");
    }

    public void Release()
    {
        lock (_gate)
        {
            _stalled = false;
            _stallFrom = null;
            _pastStallFrom = false;
            Monitor.PulseAll(_gate);
        }
    }

    private bool Holds(bool read) => _stalled || (read && !_pastStallFrom && _stallFrom is { } from && _inner.Position >= from);

    private void Gate(bool read = false)
    {
        lock (_gate)
        {
            if (!Holds(read)) return;
            _held++;
            _waiting++;
            try
            {
                while (Holds(read))
                {
                    if (_interrupted) throw new ReadInterruptedException();
                    Monitor.Wait(_gate);
                }
            }
            finally
            {
                _waiting--;
            }
        }
    }

    public int Read(Span<byte> buffer)
    {
        Gate(read: true);
        long? from;
        lock (_gate) from = _pastStallFrom ? null : _stallFrom;
        if (from is { } f && _inner.Position < f && _inner.Position + buffer.Length > f)
            buffer = buffer[..(int)(f - _inner.Position)]; // stop exactly at the stall offset
        return _inner.Read(buffer);
    }

    public long Seek(long offset)
    {
        Gate();
        long at = _inner.Seek(offset);
        lock (_gate) _pastStallFrom = _stallFrom is { } from && at >= from;
        return at;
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
