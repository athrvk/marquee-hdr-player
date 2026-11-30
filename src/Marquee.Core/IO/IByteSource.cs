namespace Marquee.Core.IO;

/// <summary>
/// Seekable-or-not byte stream that the demuxer reads through.
/// Threading: a single consumer calls Read, Seek, Length and Position (no concurrent calls).
/// Only <see cref="InterruptRead"/> and Dispose may be called from another thread; Dispose aborts a blocked Read.
/// <see cref="ClearInterrupt"/> belongs to the consumer thread.
/// <para>
/// Wrappers (a source that delegates to another) must forward <b>both</b> <see cref="InterruptRead"/> and
/// <see cref="ClearInterrupt"/>: the defaults do nothing, so a wrapper that forgets one silently swallows interrupts
/// or leaves a stale one behind.
/// </para>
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
    /// kept until it ends the next Read (or the one in progress), or until <see cref="ClearInterrupt"/>. It is never
    /// lost, but it can arrive late: an interrupt whose reason the consumer has already handled ends a later, unrelated
    /// Read (a <i>phantom</i>). Through <see cref="Demux.MediaDemuxer"/> a phantom is not harmless: the demuxer then
    /// refuses to read until a Seek. The consumer protocol below rules phantoms out.</item>
    /// <item><b>In progress only</b> (<see cref="ResilientHttpSource"/>, read only by a <see cref="ReadAheadSource"/>
    /// producer, which re-issues interrupts itself): with no Read in progress it does nothing, so it can never end a
    /// later read. <see cref="ClearInterrupt"/> has nothing to do.</item>
    /// </list>
    /// <para>
    /// <b>Required consumer protocol</b> for a sticky source (e.g. a pump that interrupts its own reads to seek):
    /// <list type="number">
    /// <item>One lock (the consumer's own, taken before the source's) pairs the interrupt with its reason. The requester
    /// records its reason (e.g. the pending seek) <i>and</i> calls <see cref="InterruptRead"/> under that lock; the
    /// consumer calls <see cref="ClearInterrupt"/> <i>and</i> takes the reason under the same lock. A reason the consumer
    /// takes therefore never leaves its interrupt behind, and an interrupt never arrives without a reason to find. A newer
    /// reason may replace one not yet acted on (a seek retargeted before it landed), the same way: replaced and
    /// interrupted again in one section of that lock; the consumer then takes only the newest.</item>
    /// <item>Defense in depth: if a Read (or <c>MediaDemuxer.TryReadPacket</c>) is interrupted and no reason is pending,
    /// treat it as a phantom and recover by re-seeking to the current resume point; never just read again, which with a
    /// demuxer would throw again forever.</item>
    /// </list>
    /// Do not interrupt a source that cannot seek (<see cref="CanSeek"/> false) while a demuxer reads it: an interrupted
    /// demuxer needs a successful Seek before it reads again, and such a source has no way to provide one.
    /// </para>
    /// Implementations must return promptly and never wait on the reading thread (wrappers may call it under a lock).
    /// The default does nothing (for sources whose reads never block for long).
    /// </summary>
    void InterruptRead()
    {
    }

    /// <summary>
    /// Discards a kept (sticky) <see cref="InterruptRead"/> that has not yet ended a Read. Consumer thread only.
    /// Call it under the same consumer lock in which the interrupt's reason is taken (see the protocol on
    /// <see cref="InterruptRead"/>); clearing outside that lock can drop an interrupt or leave a phantom.
    /// The default does nothing (sources without sticky interrupts).
    /// </summary>
    void ClearInterrupt()
    {
    }
}
