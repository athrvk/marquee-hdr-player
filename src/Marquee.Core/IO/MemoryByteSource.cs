namespace Marquee.Core.IO;

/// <summary>
/// A seekable source over bytes already in memory (a subtitle file read whole). <see cref="Length"/> is the data's
/// length; a seek outside it is clamped to <c>[0, Length]</c>. Reads never block, so there is nothing to interrupt.
/// </summary>
public sealed class MemoryByteSource(byte[] data) : IByteSource
{
    private readonly byte[] _data = data ?? throw new ArgumentNullException(nameof(data));
    private long _position;

    public long Length => _data.Length;

    public bool CanSeek => true;

    public long Position => _position;

    public int Read(Span<byte> buffer)
    {
        int n = (int)Math.Min(buffer.Length, _data.Length - _position);
        _data.AsSpan((int)_position, n).CopyTo(buffer);
        _position += n;
        return n;
    }

    public long Seek(long offset) => _position = Math.Clamp(offset, 0, _data.Length);

    public void Dispose()
    {
    }
}
