namespace Marquee.Core.IO;

/// <summary>
/// Seekable-or-not byte stream that the demuxer reads through.
/// Threading: a single consumer calls Read, Seek, Length and Position (no concurrent calls).
/// Only <see cref="InterruptRead"/> and Dispose may be called from another thread; Dispose aborts a blocked Read.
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
    /// Makes a <see cref="Read"/> that is in progress right now return early by throwing
    /// <see cref="ReadInterruptedException"/>. Safe from any thread, at any time (also after Dispose).
    /// <list type="bullet">
    /// <item>It does not fail the source, does not count toward giving up, and raises no state change.</item>
    /// <item>It only interrupts a read in progress: with none, it does nothing, so it can never end a later read.</item>
    /// <item>The interrupted read consumed nothing: <see cref="Position"/> is unchanged and the source stays usable.</item>
    /// </list>
    /// Implementations must return promptly and never wait on the reading thread (wrappers may call it under a lock).
    /// The default does nothing (for sources whose reads never block for long).
    /// </summary>
    void InterruptRead()
    {
    }
}
