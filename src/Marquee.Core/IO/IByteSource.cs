namespace Marquee.Core.IO;

/// <summary>
/// Seekable-or-not byte stream that the demuxer reads through.
/// Threading: a single consumer calls Read, Seek, Length and Position (no concurrent calls).
/// Dispose may be called from another thread to abort a blocked Read.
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
    /// </summary>
    int Read(Span<byte> buffer);

    /// <summary>Moves to an absolute offset and returns it.</summary>
    long Seek(long offset);
}
