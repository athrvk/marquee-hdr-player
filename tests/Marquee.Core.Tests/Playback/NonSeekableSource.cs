using Marquee.Core.IO;

namespace Marquee.Core.Tests.Playback;

/// <summary>A forward-only source, as a stream whose server ignores ranges: reads pass through, seeking is refused.</summary>
internal sealed class NonSeekableSource(IByteSource inner) : IByteSource
{
    public long Length => inner.Length;
    public bool CanSeek => false;
    public long Position => inner.Position;
    public int Read(Span<byte> buffer) => inner.Read(buffer);
    public long Seek(long offset) => throw new NotSupportedException("this source can't seek");
    public void InterruptRead() => inner.InterruptRead();
    public void ClearInterrupt() => inner.ClearInterrupt();
    public void Dispose() => inner.Dispose();
}
