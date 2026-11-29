namespace Marquee.Core.IO;

/// <summary>
/// Seekable-or-not byte stream that the demuxer reads through.
/// Threading: a single consumer calls Read, Seek, Length and Position (no concurrent calls).
/// Only <see cref="InterruptRead"/> and Dispose may be called from another thread; Dispose aborts a blocked Read.
/// <see cref="ClearInterrupt"/> belongs to the consumer thread.
/// </summary>
public interface IByteSource : IDisposable
{
    /// <summary>Total length in bytes, or -1 when unknown.</summary>
    long Length { get; }

    bool CanSeek { get; }

    long Position { get; }

    /// <summary>
    /// Blocks until at least one byte is available, the end of the stream is reached (returns 0),
    /// or the source fails permanently (throws <see cref="SourceFailedException"/>).
    /// Throws <see cref="ReadInterruptedException"/> when <see cref="InterruptRead"/> ended it early.
    /// </summary>
    int Read(Span<byte> buffer);

    /// <summary>Moves to an absolute offset and returns it.</summary>
    long Seek(long offset);

    /// <summary>
    /// Makes a <see cref="Read"/> return early by throwing <see cref="ReadInterruptedException"/>.
    /// Safe from any thread, at any time (also after Dispose).
    /// <list type="bullet">
    /// <item>It does not fail the source, does not count toward giving up, and raises no state change.</item>
    /// <item>The interrupted read consumed nothing: <see cref="Position"/> is unchanged and the source stays usable.</item>
    /// </list>
    /// What happens with no Read in progress depends on the source, and is one of two kinds:
    /// <list type="bullet">
    /// <item><b>Sticky</b> (<see cref="ReadAheadSource"/>, the source a demuxer consumer reads through): the interrupt is
    /// kept until it ends the next Read (or the one in progress), so it is never lost to a race with the consumer.
    /// The consumer discards a stale one with <see cref="ClearInterrupt"/> before checking why it was interrupted.</item>
    /// <item><b>In progress only</b> (<see cref="ResilientHttpSource"/>, read only by a <see cref="ReadAheadSource"/>
    /// producer, which re-issues interrupts itself): with no Read in progress it does nothing, so it can never end a
    /// later read. <see cref="ClearInterrupt"/> has nothing to do.</item>
    /// </list>
    /// Implementations must return promptly and never wait on the reading thread (wrappers may call it under a lock).
    /// The default does nothing (for sources whose reads never block for long).
    /// </summary>
    void InterruptRead()
    {
    }

    /// <summary>
    /// Discards a kept (sticky) <see cref="InterruptRead"/> that has not yet ended a Read. Consumer thread only.
    /// A consumer that reacts to interrupts calls this first and then checks its own reason for being interrupted
    /// (e.g. a pending seek); an interrupt sent after the clear then ends the next Read, so none is ever lost.
    /// The default does nothing (sources without sticky interrupts).
    /// </summary>
    void ClearInterrupt()
    {
    }
}
